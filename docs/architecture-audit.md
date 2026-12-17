# Архитектурный аудит GeoPulse

Аудит выполнен только чтением исходников (`src/`, `tests/`, `web/`, `docker-compose*.yml`, `docs/`, `observability/`, `ml/`, `sql/`, `scripts/`, `Caddyfile`, `deploy.sh`, `.github/workflows`). Файлы не изменялись. Ниже — сквозной обзор фактической архитектуры, сверенной с кодом.

---

## 1. Структура solution и роли проектов

Solution `GeoPulse.slnx` — 9 прикладных проектов + тесты. Все на **.NET 10** (`net10.0`), `Nullable` + `ImplicitUsings`.

| Проект | Тип | Роль | Ссылки на проекты | Ключевые NuGet |
|---|---|---|---|---|
| **GeoPulse.Core** | library | Доменные модели, контракты событий, геодезия, интерфейсы репозиториев | — | — (чистый) |
| **GeoPulse.Infrastructure** | library | EF Core-модель PostgreSQL, сущности, миграции, репозитории, `WellIdCache` | Core | EF Core 10, Npgsql |
| **GeoPulse.Messaging** | library | Общий разбор сообщений (`EventClassifier`, `SodirEventClassifier`), `DlqPublisher`, `TopicProvisioner`, `KafkaTelemetry` (W3C-контекст в заголовках Kafka) | Core | Confluent.Kafka |
| **GeoPulse.ClickHouse** | library | Единый DDL базы `gp` (`ClickHouseSchema` + `EnsureAsync`) | — (только пакет) | ClickHouse.Client |
| **GeoPulse.AI** | library | RAG-абстракции: `IChatClient`, `IEmbeddingGenerator`, `Qdrant.Client`, индексация/поиск/чанкер | Core | Microsoft.Extensions.AI, Qdrant.Client |
| **GeoPulse.Ingestion.Service** | exe | Одноразовый импортёр Volve (Excel+WITSML) и SODIR (CSV) → Kafka | **Core + Messaging (KafkaTelemetry)** | ExcelDataReader, Confluent.Kafka |
| **GeoPulse.Consumer** | exe | `ProductionConsumerService` (Kafka→PG) + `SodirConsumerWorker` (sodir-ingest→PG) | Core, Infrastructure, Messaging | Confluent.Kafka |
| **GeoPulse.CHIngest** | exe | `CHIngestService` (Kafka→ClickHouse) + `SodirCHIngestWorker` (→ClickHouse+Qdrant) | Core, Infrastructure, Messaging, ClickHouse, AI | Confluent.Kafka |
| **GeoPulse.WebAPI** | web | REST API + раздача `web/` + прогноз + отчёты + RAG-эндпоинты | Core, Infrastructure, ClickHouse, AI | ClosedXML, Swashbuckle, prometheus-net, OnnxRuntime, OpenTelemetry (OTLP, и в Release) |
| **GeoPulse.Tests** | test | xUnit + Testcontainers (Postgres/Kafka/ClickHouse) | все 9 проектов | Testcontainers 4.16, xUnit |

**Граф зависимостей** (нижний уровень → верхний):

```
Core
 ├─ Infrastructure ──────────────┐
 ├─ Messaging ───────────────────┤
 ├─ AI ──────────────────────────┤
 ├─ Ingestion.Service ── Core+Messaging — в БД не пишет
 ├─ Consumer ── Core+Infra+Messaging
 ├─ CHIngest ── Core+Infra+Messaging+ClickHouse+AI
 └─ WebAPI ───── Core+Infra+ClickHouse+AI
ClickHouse (без проектных ссылок) ← CHIngest, WebAPI
```

Ключевые архитектурные решения: **ingestion не ссылается на Infrastructure** (ADR-003) — парсер знает только форматы файлов и формат событий; **общие библиотеки** вынесены, чтобы Consumer/CHIngest не дублировали `Classify`/DLQ/DDL/резолв `well_id` (ADR-012); **WebAPI разделён на слои** — `Analytics/` (порт `IMonthlyProductionReader`), `Reports/` (загрузчик + метрики + 2 генератора), `Health/`, `Forecast/` (ADR-014).

---

## 2. Потоки данных и событийные пайплайны

### 2.1 Контур Volve (`production-daily`)

```
data/Volve_Production_data/Volve production data.xlsx (лист "Daily Production Data")
data/Volve_Well_technical_data/WellWellbore/**/*_ACTUAL   (текстовые WITSML-выгрузки)
        │  IngestionService.RunAsync()
        ▼
Kafka "production-daily"   (ключ = npdWellBoreCode, 3 типа событий в ОДНОМ топике)
        ├─▶ Consumer  (группа geopulse-consumer)      ──▶ PostgreSQL (точечные данные)
        ├─▶ CHIngest  (группа geopulse-chingest)      ──▶ ClickHouse gp (сырые события)
        └─▶ "production-daily-dlq" (ошибочные, заголовки reason/source-topic)
```

Порядок публикации в `IngestionService` (гарантирует корректный резолв `npdWellBoreCode → well_id`):
1. `well.registered` — по уникальным кодам, **сортировка по возрастанию кода** (до всех остальных событий);
2. `well.trajectory` — один event на ствол (сопоставление `*_ACTUAL` по имени родительского каталога, `/`→`_`);
3. `production.daily` — по строкам Excel.

Ключ сообщения = `npdWellBoreCode` → все события одной скважины идут в одну партицию, порядок внутри скважины сохраняется. Продюсер — `Produce` + `Flush(30s)`, ошибка доставки только логируется. Консьюмеры — `EnableAutoCommit=false`, `AutoOffsetReset=Earliest`, коммит **после** успешной обработки/отправки в DLQ; батч добычи (500) сбрасывается при простое топика (`Consume(250ms)→null`).

### 2.2 Контур SODIR (`sodir-ingest`) + RAG

```
data/sodir/wellbore_development_all.csv, wellbore_exploration_all.csv,
          field_production_monthly.csv, field_description.csv
        │  SodirIngestionService (ED50→WGS84 через CoordinateTransform.Ed50DegreesToWgs84)
        ▼
Kafka "sodir-ingest"   (3 типа событий: sodir.wellbore / sodir.field.production.monthly / sodir.field.description)
        ├─▶ SodirConsumerWorker   (группа geopulse-sodir-consumer)  ──▶ PostgreSQL sodir_wellbores
        │      (события добычи/описаний просто подтверждает — их пишет CHIngest)
        └─▶ SodirCHIngestWorker   (группа geopulse-sodir-chingest)
                ├─▶ ClickHouse gp.field_production_monthly
                └─▶ Qdrant geopulse_docs (чанкинг + эмбеддинги, идемпотентный upsert)
```

Контуры **не пересекаются**: два отдельных топика, два отдельных классификатора (`EventClassifier` жёстко привязан к Volve, `SodirEventClassifier` — к SODIR), четыре consumer-группы. Оба топика создаются `TopicProvisioner` при старте консьюмеров (ADR-015: Kafka KIP-361 не создаёт топик по подписке).

**Конверт события** — единый (`Core/Events`): `{eventType, schemaVersion, data}`, camelCase, `schemaVersion=1`. Ошибки → DLQ с причинами из `DlqReasons` (общий реестр: `well.not.found`, `unknown.well`, `unparseable.json`, `unknown.schemaVersion:<v>`, `unparseable.*.event`, `unknown.eventType:<t>` и т.д.). Формат DLQ: оригинальные key/value + заголовки `reason` и `source-topic`.

---

## 3. Хранилища и схемы (с дедупликацией)

### PostgreSQL (`geopulse_core`, схема `public`, snake_case)

| Таблица | Назначение | Идемпотентность |
|---|---|---|
| `wells` | справочник стволов (`npd_well_bore_code` уникален) | `ON CONFLICT (npd_well_bore_code) DO UPDATE` |
| `daily_production` | суточная добыча (13 числовых полей) | `ON CONFLICT (well_id, date) DO NOTHING`, PK `uuid` |
| `well_locations` | устья WGS84 (1:1) | `ON CONFLICT (well_id) DO UPDATE` (из `Surface EW/NS` траектории + сид `sql/seed_well_locations.sql`) |
| `well_trajectories` | замеры MD/TVD/инклинометрия/азимут/Easting/Northing (ED50/UTM31N) | `ON CONFLICT (well_id, md) DO NOTHING` |
| `well_trajectory_meta` | забой TD (1:1) | `ON CONFLICT (well_id) DO UPDATE` |
| `sodir_wellbores` | справочник стволов SODIR (development+exploration) | `ON CONFLICT (npd_well_bore_code) DO UPDATE` |

Миграции применяет `Consumer` при старте (`db.Database.MigrateAsync`). Целостность: FK с `ON DELETE CASCADE`, уникальные индексы.

### ClickHouse (`gp`)

Все таблицы на движке **ReplacingMergeTree**, дедупликация повторов топика — при чтении `FINAL`:

| Таблица | ORDER BY (ключ дедупликации) |
|---|---|
| `gp.wells` | `npd_well_bore_code` (в API не используется) |
| `gp.production_daily` | `(npd_well_bore_code, date)` — сырьё для аналитики |
| `gp.field_production_monthly` | `(npd_information_carrier, year, month)` — SODIR-добыча |

DDL создаётся `ClickHouseSchema.EnsureAsync` из кода (отдельного DDL-файла нет). Особенность: `null` из события → `0` в ClickHouse (`Float(null)→"0"`), в PostgreSQL сохраняется настоящий `NULL` — «нет данных» и «ноль» в ClickHouse неразличимы.

### Qdrant (`geopulse_docs`)

- Коллекция **1024 измерения** (мультиязычная модель `bge-m3`), метрика `Cosine`, payload full-text индекс на `content`. При несовпадении размерности существующей коллекции с `AI:Embedding:Dimensions` `QdrantCollectionInitializer` логирует warning и пересоздаёт коллекцию (после чего требуется переиндексация).
- PointId — **детерминированный UUID v5-like** (`DeterministicPointId.FromString`) от `"{fldNpdidField}:{heading}:{chunkIndex}"` → повторная индексация перезаписывает ту же точку (идемпотентно). `source_ref` продублирован в payload.
- Payload: `source_type="field_description"`, `field_name`, `well_name`, `heading`, `content`, `source_ref`.

---

## 4. Доменная логика, прогноз и AI

### 4.1 Гибридный прогноз (`/api/forecast`)

Три компонента, склеенных в `ForecastService`:

1. **Детерминированный эталон — Арпс + ВНФ** (`ArpsWorCalculator`, чистые функции):
   - кривая Арпса `q(t) = qi/(1+b·Di·t)^(1/b)` (сетка `b∈[0,0.8]` + МНК), окно 8–12 стабильных месяцев (≥500 ч);
   - характеристика вытеснения Назарова–Сипачёва `ln(ВНФ) = A + B·Qн.нак`, автоподбор участка 8–36 мес по max R² при `B>0`; свободный член **заякорен на дату отсечки** (`A = ln(ВНФ_отсечки) − B·Qн.нак_отсечки`);
   - ОИЗ интегрируются до экономического предела (обводнённость 98% или дебит 5 м³/сут, `MaxEconomicMonths=600`).

2. **Physics-Informed CatBoost → ONNX** (`ml/train_forecast.py` → `Models/*.onnx`, инференс `Microsoft.ML.OnnxRuntime`):
   - целевая величина — **среднесуточный дебит работающей скважины** `q_oil = oil/(on_stream_hrs/24)`, м³/сут;
   - 12 признаков (порядок синхронен `ForecastFeatures.Build` ⇄ `FEATURES` в Python): лаги 1/2/3/6, `water_cut_lag_1`, `roll_mean_3`, `trend`, сезонность `sin/cos`, `cum_oil`, `cum_liquid`, `decline_rate_3`;
   - **таргет нефти — относительный коэффициент падения** `q_i/q_{i-1}` (убирает «прокси размера скважины»); вода — из модели `watercut_forecast.onnx` с зажимом `[0, 0.995]`, `q_w = q_o·wc/(1−wc)`; рекурсивный прогноз 6 шагов с **монотонным затуханием** (`min(prevOil*factor, prevOil)`).

3. **Правила физичности**: нагнетательные (`WI`) исключаются; месяцы `on_stream_hrs<120` — простой; **правило остановленного фонда** (`isStopped`) → базовый прогноз строго 0 без «воскрешения»; потолок обводнённости 92% + рост ≤2%/мес. Режимы `retro` (ретропрогноз-валидация, по умолчанию) / `current` / явный `cutoffDate`; интерактивные окна Арпса/ВНФ с ползунков (`arpsStart/End`, `worStart/End`).

Результат из ADR-018: MAPE нефти 16.7% (было 65.6%), обводнённость 6.98%. Метрики лежат в `Models/forecast_metrics.json` (загружаются при старте, при отсутствии моделей `/api/forecast` → 503 без падения).

### 4.2 RAG (`/api/documents/*`)

- Стек: `Microsoft.Extensions.AI` (`IChatClient`, `IEmbeddingGenerator<string, Embedding<float>>`) через OpenAI-совместимые endpoint'ы + `Qdrant.Client` (gRPC 6334).
- **Локально** — Ollama (`qwen3:8b` чат, `bge-m3` 1024d эмбеддинги), профиль `local-ai` (ROCm, `/dev/kfd`+`/dev/dri`). **Прод** — DeepSeek (`deepseek-chat` чат) + настраиваемый OpenAI-совместимый embedding (`AI:Embedding:*`, по умолчанию `bge-m3`, 1024 измерения).
- `GET /api/documents/search?q=&field=&top=` — гибридный поиск: вектор + keyword-фильтр по `field_name`, `scoreThreshold=0.48` (из `AI:Search`; баланс между кросс-языковыми совпадениями `bge-m3` и шумными чанками со score ~0.45, которые иначе попадают в контекст на запросах вроде «2+2 ?»). Фильтр поля собирает `QdrantFieldFilter`: keyword-match в Qdrant регистрозависим, поэтому к значению добавляются варианты в верхнем/нижнем регистре («Volve» находит отчёты `VOLVE`, а `BRAGE` не попадает в выдачу).
- `POST /api/documents/ask` — RAG, `IChatClient` вызывается всегда; при недоступности чат-модели — 503. **Два режима заземления**: режим A (`sources.Count > 0`) — контекст из top-5 чанков и гибридный системный промпт: приоритет фактам из `Context` со ссылками `[Field/Heading]`, но при неполном покрытии (вопрос о конкретной скважине вроде `15/9-F-12`, а в выдаче только `Discovery_report`/`Volve PUD` уровня поля) — не однострочный отказ, а пометка пробела + полезный ответ по контексту поля и общим знаниям нефтегаза без выдумывания метрик/дат; режим B (`sources.Count == 0`) — fallback-промпт общего помощника GeoPulse (Volve/SODIR, приветствия, мета-вопросы, простая математика, общие вопросы нефтегаза), который запрещает выдумывать конкретные метрики/операторов/даты и явно помечает в конце ответа, что подходящих документов в базе знаний не найдено (ответ 200 с пустым `sources`).
- Чанкер `TextChunker`: по словам, 1800 символов, перекрытие 200; коллекция создаётся лениво (`QdrantCollectionInitializer`, потокобезопасно, с SemaphoreSlim).

---

## 5. Фронтенд и деплой

### 5.1 `web/` — как UI работает с API

Статические файлы раздаёт сам WebAPI (`UseStaticFiles`, папка `web/` копируется в вывод/образ через csproj). **Без CDN**: Leaflet, ECharts, шрифт Inter — в `web/vendor/`.

| Страница | Используемые эндпоинты |
|---|---|
| Карта `/` (`app.js`) | `GET /api/wells`, `/api/wells/{code}/trajectory`, `/api/Analytics/monthly?wellId=`, `/api/Analytics/summary`, `/api/Reports/wells/{code}.xlsx` |
| Отчёты (`reports.js`) | `/api/wells`, `/api/Analytics/summary`, `/api/Analytics/monthly?wellId=` (батчами по 2), `/api/Reports/monthly.xlsx|csv` |
| Прогноз (`forecast.js`) | `/api/forecast` (+ползунки → debounce 250 мс), `/api/wells`, `/api/Analytics/monthly` |
| «О проекте» | статика |

График скважины — ECharts (нефть/вода); карта — Leaflet (устья, траектории, забои); обводнённость/пик/период считаются на клиенте (`app.js`, формулы совпадают с серверным `ReportMetrics`). Серверный пересчёт Арпса/ВНФ — только на бэкенде (формулы на клиенте не дублируются).

### 5.2 Docker Compose топология

**Локально (`docker-compose.yml`)** — 7 постоянных сервисов (`postgres`, `clickhouse`, `qdrant`, `kafka`, `kafka-ui`, `consumer`, `chingest`, `webapi`), учётные данные зашиты в файл, `.env` не нужен; порты наружу для отладки (5432/8123/9000/9092/8080/5146/6333-6334). Образы собираются из локальных исходников. Профили: `init` (ingestion), `local-ai` (ollama), `observability`.

**Прод (`docker-compose.prod.yml`)** — постоянный состав `postgres, kafka, clickhouse, qdrant, consumer, chingest, webapi, caddy`; наружу только 80/443 у Caddy. Образы из `ghcr.io/${OWNER}/geopulse-*:${DOCKER_TAG}`. Caddy — авто-TLS Let's Encrypt + резервный вход по `http://{$FALLBACK_IP}`, `/metrics` закрыт (`respond 404`), reverse_proxy → `webapi:5146`.

**Ограничение 3 ГБ RAM** (намеренно низкие `mem_limit`):

| Сервис | Лимит |
|---|---|
| postgres | 256m |
| kafka | 768m (`KAFKA_HEAP_OPTS=-Xmx384m`) |
| clickhouse | 1536m (внутренний `max_server_memory_usage` = 1.4 ГиБ, `observability/clickhouse/*.xml`) |
| qdrant | 450m |
| embeddings | 550m (`bge-m3-Q4_K_M.gguf`, CPU-эмбеддер) |
| consumer / chingest | 256m каждый |
| webapi | 384m (в т.ч. ONNX Runtime cross-encoder реранкер) |
| caddy | 64m |
| prometheus / grafana / node-exporter / jaeger | 256m / 192m / 64m / 256m |

Сумма потолков cgroup: основной стек — `4520m` (~4.41 ГиБ), с профилем `observability` — `5288m` (~5.16 ГиБ). `mem_limit` — предохранительные потолки, а не резервирование: фактический RSS стека ~1.7 ГБ, поэтому сумма лимитов намеренно выше объёма 3 ГБ RAM.

Дополнительно память ClickHouse срезают: `SETTINGS max_threads=2, max_bytes_before_external_group_by=150000000` (в SQL WebAPI), профиль `users.d/query_limits.xml` (внешняя агрегация от 192 МиБ), `CachedMonthlyProductionReader` (кэш 30 с + SemaphoreSlim(2) + защита от stampede), фронтенд `concurrency=2`.

**CI/CD** (`.github/workflows/pipeline.yml`): `build-and-test` (build + `dotnet format --verify-no-changes` + `dotnet ef migrations has-pending-model-changes` + `dotnet test`) → `frontend-check` (`node tests/frontend/webapp-check.js`) → `build-and-push` (4 образа в ghcr.io) → `deploy` (SSH → `deploy.sh`: миграции **до** старта сервисов, идемпотентное создание топиков, health-gate 60 с, откат по тегу).

---

## 6. Пробелы и технический долг

**Связность данных (главный пробел).**
1. **Volve и SODIR не связаны.** Контуры разделены на уровне топиков, потребителей и таблиц. Оба содержат `npd_well_bore_code`, но **никакого join/сопоставления нет**: `sodir_wellbores` (PG) и `wells` (PG) не связаны; `gp.field_production_monthly` адресуется `npd_information_carrier` (месторождение/открытие), а не стволами. Прогноз работает только по Volve (7 скважин), SODIR-добыча по месторождениям в прогноз/аналитику не попадает.
2. **SODIR-данные не имеют UI/API.** Импортированные `sodir_wellbores` и `gp.field_production_monthly` **не отдаются** никаким эндпоинтом и не показываются в `web/` — единственный «выход» SODIR — RAG-поиск по описаниям месторождений. Потенциально мёртвые данные.
3. **RAG покрывает только `field_description.csv`** (текстовые описания). Технические PDF/XML из Volve (отчёты бурения, перфорации, керн) не индексируются — хотя Qdrant-чанкер заявлен как «и будущие PDF/XML-отчёты».

**Наблюдаемость и эксплуатация.**
4. **`/health` проверяет только PostgreSQL.** ClickHouse/Kafka/Qdrant не прозваниваются — при падении ClickHouse `/health` вернёт 200, а `/api/Analytics/*` — 500 (задокументировано как открытый вопрос в `features.md`).
5. **DLQ без ретраев и алертов.** Нет автоматического реплея/переупаковки и мониторинга размера DLQ; в проде нет `kafka-ui` (только локально) — разбор DLQ вручную через `kafka-console-consumer`.
6. **Число партиций** (1 локально vs 3 в проде) — помечено в `architecture.md` как «[УТОЧНИТЬ]»; объём RAM унифицирован на 3 ГБ во всех документах и комментариях.

**Качество/консистентность.**
7. **`null→0` в ClickHouse** — семантика «нет данных» теряется (осознанно, ADR/features), но `days_count = count()` строк, а не дней с добычей.
8. **`/api/Analytics/monthly` принимает и `wellId`, и `wellCode`** — устаревший контракт, миграция на `wellCode` отложена (ADR-013).
9. **Тип скважины = мода `WELL_TYPE`** без детерминированного `ThenBy` при равенстве; сопоставление траекторий по имени каталога может молча не сработать для расходящихся имён.
10. **Смена embedding-модели требует переиндексации** — размерность берётся из `AI:Embedding:Dimensions`, `QdrantCollectionInitializer` сверяет её с существующей коллекцией и пересоздаёт коллекцию при несовпадении (с warning в логе), но векторы после пересоздания нужно залить заново (`--source sodir` / `--source reports`).

**Производительность/надёжность.**
11. **Ingestion — только one-shot** (`profile: init`): нет инкрементальной/плановой загрузки; переимпорт — полный реплей (идемпотентно, но без «дельты»).
12. **Qdrant-индексация молча проглатывает ошибки** (`catch` → лог) — чанки могут не дойти до коллекции до следующего реимпорта; в DLQ не попадает.
13. **ClickHouse-соединение открывается на каждый батч** в CHIngest (`InsertDailyBatchAsync`/`InsertBatchAsync`) — на объёме ~15 тыс. строк некритично, но при росте данных станет заметным.
14. **Нет аутентификации/авторизации** нигде; Swagger открыт в проде (осознанно для витрины, но риск).

**Рекомендуемые следующие шаги (по убыванию эффекта):** связать Volve↔SODIR по `npd_well_bore_code` и вывести SODIR в API/UI (или задокументировать намеренно отдельный контур); расширить `/health` пробами ClickHouse/Kafka/Qdrant; добавить реплей/алертинг DLQ; закрыть Swagger/добавить authN в проде; убрать дублирующий `wellId` из аналитики; уточнить единую политику партиций и RAM.

---

**Охват проверки:** сверены все 9 csproj, `GeoPulse.slnx`, оба compose-файла, `Caddyfile`, `deploy.sh` (начало), `.env.example`, `observability/*`, `ml/train_forecast.py`, `sql/seed_well_locations.sql`, все ключевые `*.cs` по пайплайну (ingestion, consumer, chingest, messaging, clickhouse, AI, WebAPI/Program+Controllers+Forecast+Analytics+Reports), `web/*.js` (вызовы API), `.github/workflows/pipeline.yml`, а также `docs/*` (architecture/domain/decisions/features) — документация в целом согласуется с кодом, расхождения зафиксированы выше. Контрольные числа датасета (из docs): 15 634 суточных строки, 7 скважин, 526 помесячных агрегатов, `totalOilVol ≈ 10 037 080.61 м³`.

Сборку/тесты в рамках read-only-аудита не запускал (это изменяющая состояние операция). Если нужно, могу после переключения в Act-режим прогнать `dotnet build && dotnet test` для живой валидации — либо точечно разобрать любой из пунктов «Пробелы» глубже.