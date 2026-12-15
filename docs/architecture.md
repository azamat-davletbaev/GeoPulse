# Архитектура GeoPulse

Документ описывает фактическую архитектуру решения — только то, что реализовано в коде.

**Файлы-источники для этого раздела**

| Файл | Что взято |
| --- | --- |
| `docker-compose.yml`, `docker-compose.prod.yml` | состав сервисов, образы, порты, тома, healthcheck'и, лимиты памяти |
| `deploy.sh`, `scripts/bootstrap-server.sh` | порядок запуска, миграции, создание топиков, health-check |
| `src/GeoPulse.Ingestion.Service/IngestionService.cs`, `TrajectoryParser.cs`, `Sodir/*.cs`, `appsettings.json` | источник данных, что и в каком порядке публикуется |
| `src/GeoPulse.Consumer/ProductionConsumerService.cs`, `Program.cs` | чтение Kafka, SQL-запись в PostgreSQL, DLQ |
| `src/GeoPulse.CHIngest/CHIngestService.cs` | DDL ClickHouse, чтение Kafka, резолв `npdWellBoreCode → well_id` |
| `src/GeoPulse.Messaging/*` (`EventClassifier`, `DlqPublisher`) | единый разбор сообщений и формат DLQ для обоих читателей |
| `src/GeoPulse.ClickHouse/ClickHouseSchema.cs` | DDL базы `gp` и её таблиц — один источник для CHIngest |
| `src/GeoPulse.Infrastructure/WellIds/WellIdCache.cs` | резолв `npdWellBoreCode → well_id` с кэшем (общий для Consumer и CHIngest) |
| `src/GeoPulse.WebAPI/Analytics/*`, `Reports/*`, `Health/*`, контроллеры | что читает API, из какого хранилища |
| `src/GeoPulse.Core/Events/*` | конверт и поля событий, `schemaVersion`, причины DLQ |
| `Caddyfile`, `.github/workflows/*.yml` | входная точка TLS и CI/CD |

## 1. Поток данных

```mermaid
flowchart LR
    XLSX["data/Volve_Production_data/<br/>Volve production data.xlsx"] --> ING[GeoPulse.Ingestion.Service]
    WITSML["data/Volve_Well_technical_data/<br/>WellWellbore/**/*_ACTUAL"] --> ING
    ING -->|"well.registered, well.trajectory, production.daily<br/>(key = npdWellBoreCode)"| K[(Kafka<br/>production-daily)]
    K --> CON[GeoPulse.Consumer]
    K --> CHI[GeoPulse.CHIngest]
    CON -->|"upsert + ON CONFLICT DO NOTHING"| PG[(PostgreSQL<br/>geopulse_core)]
    CON --> DLQ
    CHI -->|"INSERT (ReplacingMergeTree)"| CH[(ClickHouse<br/>gp)]
    CHI -->|"SELECT npd_well_bore_code, id FROM wells"| PG
    CHI --> DLQ
    CH -->|"production_daily FINAL, агрегация на лету"| API

    SODIR_CSV["data/sodir/*.csv<br/>(wellbore_* / field_* / map_* )"] --> SODIR_ING[Ingestion.Service<br/>--source sodir]
    SODIR_ING -->|"sodir.wellbore, sodir.field.production.monthly,<br/>sodir.field.description, sodir.licence.polygon, sodir.field.polygon"| SK[(Kafka<br/>sodir-ingest)]
    SK --> SCON[SodirConsumerWorker<br/>(в Consumer)]
    SK --> SCHI[SodirCHIngestWorker<br/>(в CHIngest)]
    SCON -->|"ON CONFLICT DO UPDATE"| SODIR_PG[(PostgreSQL<br/>sodir_wellbores / sodir_fields / sodir_licences)]
    SCHI -->|"ReplacingMergeTree"| SODIR_CH[(ClickHouse<br/>gp.field_production_monthly)]
    SCHI -->|"чанкинг + эмбеддинги 1024d"| QD[(Qdrant<br/>geopulse_docs)]

    API[GeoPulse.WebAPI] -->|"скважины, суточная добыча, траектории"| PG
    API -->|"RAG /api/documents/*"| QD
    WEB["web/ — Leaflet + ECharts<br/>(статика из WebAPI)"] -->|"fetch /api/*"| API
    CADDY[Caddy] -->|"reverse_proxy webapi:5146"| API
```

Текстовый эквивалент — в `README.md` (раздел «Архитектура»); здесь диаграмма не дублируется.

## 2. Сервисы: что читает, что пишет, зачем существует

| Сервис | Читает | Пишет | Зачем существует |
| --- | --- | --- | --- |
| `GeoPulse.Ingestion.Service` | Volve: Excel `data/Volve_Production_data/Volve production data.xlsx` (лист `Daily Production Data`), текстовые файлы `data/Volve_Well_technical_data/WellWellbore/**/*_ACTUAL`; SODIR: CSV `data/sodir/*.csv` | Kafka: Volve → `production-daily`, SODIR → `sodir-ingest` | Единственное место, где разбираются «сырые» датасеты Volve и SODIR. В БД не пишет вообще: его задача — превратить файлы в события. Контур выбирается флагом `--source` (`volve`, `sodir` или `all`; по умолчанию `volve`), поэтому CI и существующие команды работают без изменений. Запускается одноразово (`profiles: ["init"]` в обоих compose-файлах, `docker compose run --rm ingestion [--source ...]`). |
| `GeoPulse.Consumer` | Volve: Kafka `production-daily` (группа `geopulse-consumer`), `Kafka:BatchSize` (по умолчанию 500); SODIR: `sodir-ingest` (группа `geopulse-sodir-consumer`, второй hosted service `SodirConsumerWorker`) | PostgreSQL: `wells` (upsert по `npd_well_bore_code`), `daily_production` (`ON CONFLICT (well_id, date) DO NOTHING`), `well_trajectories` (`ON CONFLICT (well_id, md) DO NOTHING`), `well_trajectory_meta` (upsert по `well_id`), `sodir_wellbores` (`ON CONFLICT (npd_well_bore_code) DO UPDATE`), `sodir_fields` / `sodir_licences` (справочники и геометрия `geometry_geojson jsonb`, `ON CONFLICT DO UPDATE`), `sodir_wellbore_formation_tops`; Kafka `production-daily-dlq` / `sodir-ingest-dlq` | «Точечное» хранилище: на старте сам применяет EF Core миграции (`db.Database.MigrateAsync`), затем идемпотентно переносит события в PostgreSQL. |
| `GeoPulse.CHIngest` | Volve: Kafka `production-daily` (группа `geopulse-chingest`), PostgreSQL `wells` через общий `WellIdCache` (первый запрос читает справочник целиком, промах уточняется точечным `SELECT id`); SODIR: `sodir-ingest` (группа `geopulse-sodir-chingest`, второй hosted service `SodirCHIngestWorker`) | ClickHouse: `gp.wells`, `gp.production_daily`, `gp.field_production_monthly` (движок `ReplacingMergeTree`); Qdrant `geopulse_docs` (чанкинг описаний + эмбеддинги); Kafka `production-daily-dlq` / `sodir-ingest-dlq` | Второй независимый читатель того же топика: складывает сырые суточные события в колоночную БД для аналитики; SODIR-контур пишет помесячную добычу в ClickHouse и индексирует описания месторождений в Qdrant. События `well.trajectory` распознаёт, но в ClickHouse не пишет (геометрия — не таймсерия). Схему создаёт через `ClickHouseSchema.EnsureAsync`. |
| `GeoPulse.WebAPI` | PostgreSQL: `wells`, `well_locations`, `well_trajectory_meta`, `daily_production`, `well_trajectories`, `sodir_licences` / `sodir_fields` (геометрии `geometry_geojson`); ClickHouse `gp.production_daily FINAL` (помесячные суммы считаются на лету, `GROUP BY well_id, year, month`) | Ничего (read-only); отдаёт статику `web/` (`UseStaticFiles`), `/swagger` и GeoJSON слоёв SODIR (`GET /api/sodir/licences`, `GET /api/sodir/fields`) | Единая точка входа для клиента: REST API + раздача фронтенда. |
| `postgres` (`postgres:17-alpine`) | — | — | Точечные данные, справочники, уникальные ограничения. |
| `clickhouse` (`clickhouse/clickhouse-server:24.8`) | — | — | Сырые суточные события; помесячная аналитика агрегируется из них на лету. |
| `qdrant` (`qdrant/qdrant:latest`, gRPC 6334 / HTTP 6333) | — | — | Векторное хранилище RAG: коллекция `geopulse_docs` (1024 измерения, Cosine). Только внутренняя сеть, порты наружу не публикуются. |
| `kafka` (`apache/kafka:4.0.0`, один узел KRaft: `KAFKA_PROCESS_ROLES=broker,controller`) | — | — | Шина между импортом и двумя читателями. |
| `kafka-ui` (`provectuslabs/kafka-ui:latest`, порт 8080) | — | — | Только локальная разработка (`docker-compose.yml`); в прод-стек не входит. |
| `caddy` (`caddy:2.8-alpine`) | — | — | Единственный контейнер, смотрящий наружу (80/443): TLS Let's Encrypt для `DOMAIN` плюс резервный вход по `http://{$FALLBACK_IP}`. Проксирует всё на `webapi:5146`. |

### 2.1 Почему ingestion не пишет в БД

`IngestionService` вообще не содержит ссылки на `GeoPulse.Infrastructure` (см. `GeoPulse.Ingestion.Service.csproj` — только `GeoPulse.Core`, `Confluent.Kafka`, `ExcelDataReader`). Это осознанное разделение: парсер знает только формат файлов и формат событий, а схему БД знают потребители. Отсюда же следует, что повторный запуск ingestion безопасен и не требует миграций.

### 2.2 Общие библиотеки (без дублирования между сервисами)

| Библиотека | Что внутри | Кто использует |
| --- | --- | --- |
| `GeoPulse.Messaging` | `EventClassifier` (разбор конверта: `eventType`/`schemaVersion`, десериализация данных, причина отбраковки) и `DlqPublisher` (публикация в DLQ с заголовками `reason`/`source-topic`) | `Consumer`, `CHIngest` |
| `GeoPulse.ClickHouse` | `ClickHouseSchema`: DDL базы `gp` и двух таблиц + идемпотентное `EnsureAsync` | `CHIngest`, `WebAPI` (имена таблиц), тесты |
| `GeoPulse.Infrastructure/WellIds` | `WellIdCache` — реализация `IWellIdResolver` (кэш положительных результатов, промах уточняется запросом) | `Consumer`, `CHIngest` |

До выноса этих библиотек `Classify`, публикация в DLQ, DDL ClickHouse и резолв `well_id` были скопированы в двух сервисах; одна и та же ситуация могла помечаться в DLQ по-разному.

## 3. Почему два хранилища: PostgreSQL и ClickHouse

Разделение проверено по коду — каждый запрос уходит строго в одно из хранилищ.

**PostgreSQL (`geopulse_core`, схема `public`) — «точечные» запросы и ограничения целостности:**

| Запрос в коде | Источник |
| --- | --- |
| `SELECT ... FROM wells WHERE id = @id` / `WHERE npd_well_bore_code = @code` | `WellRepository.GetByIdAsync`, `GetByNpdWellBoreCodeAsync` |
| `SELECT ... FROM wells ... ORDER BY npd_well_bore_code` (+ `Include` локаций и метаданных) | `WellRepository.GetAllAsync`, `GetAllWithLocationsAsync` |
| `SELECT ... FROM daily_production WHERE well_id = @id AND date BETWEEN ... ORDER BY date LIMIT/OFFSET` + отдельный `COUNT(*)` | `DailyProductionRepository.BuildFilteredQuery`, `GetPageAsync` |
| `SELECT MIN(date), MAX(date), COUNT(*) ... GROUP BY well_id` | `DailyProductionRepository.GetCoverageAsync` |
| `SELECT ... FROM well_trajectories WHERE well_id = @id ORDER BY md` | `WellTrajectoryRepository.GetByWellIdAsync` |
| `INSERT ... ON CONFLICT (...) DO NOTHING / DO UPDATE` | `ProductionConsumerService` |

Что даёт PostgreSQL и чего нет у ClickHouse: уникальные индексы (`IX_wells_npd_well_bore_code`, `IX_daily_production_well_id_date`), внешние ключи с `ON DELETE CASCADE`, транзакционный `ON CONFLICT` для идемпотентного upsert, EF Core миграции. Всё это — про точечные записи и целостность справочника.

**ClickHouse (`gp`) — агрегаты по всей истории:**

| Запрос в коде | Источник |
| --- | --- |
| `SELECT sum(oil_vol), sum(gas_vol), sum(water_vol), sum(water_injection_vol), sum(on_stream_hrs), count() FROM gp.production_daily FINAL` | `ClickHouseAnalyticsService.GetSummaryAsync` |
| `SELECT well_id, toYear(date) AS year, toMonth(date) AS month, sum(oil_vol), sum(gas_vol), sum(water_vol), sum(water_injection_vol), sum(on_stream_hrs), count() AS days_count FROM gp.production_daily FINAL GROUP BY well_id, year, month ORDER BY year, month, well_id` | `ClickHouseAnalyticsService.GetAllMonthlyAsync` |
| тот же агрегат с `WHERE well_id = {wellId:UInt32} GROUP BY well_id, year, month ORDER BY year, month` | `ClickHouseAnalyticsService.GetMonthlyByWellAsync` |

Что даёт ClickHouse: `sum()` по всем строкам за всё время одним запросом, `GROUP BY well_id, year, month` по 15 634 суточным строкам на лету (единицы миллисекунд вместо отдельного сервиса и минуты лага), `ReplacingMergeTree` + чтение `FINAL` вместо ручной дедупликации повторов из топика. В PostgreSQL такой запрос упирался бы в построчное чтение и в конкуренцию с OLTP-нагрузкой справочника.

**Аналитика только в ClickHouse.** Единственный источник аналитики — `gp.production_daily`; помесячные суммы считаются на лету в `ClickHouseAnalyticsService` (реализация порта `IMonthlyProductionReader`), от которого зависят `AnalyticsController` (отдаёт DTO) и `ReportDataLoader` (данные отчётов). Предвычисленной таблицы агрегатов нет (ADR-016). PostgreSQL-схема `analytics` из ранней версии удалена миграцией `DropUnusedAnalyticsMonthlyProduction` — код её никогда не читал и не писал.

**Слои API.** `WebAPI` разделён по ответственности: `Analytics/` — порт и реализация чтения агрегатов, `Reports/` — `ReportDataLoader` (данные + метрики через `ReportMetrics`) и два генератора форматов (`XlsxReportWriter`, `CsvReportWriter`), `Health/` — проба БД для `/health`, `Models/Api` и `Models/Reports` — контракты ответов и внутренние модели отчётов соответственно.

## 4. Почему Kafka как шина

Kafka здесь решает три конкретные задачи, которые видны в коде:

1. **Два независимых потребителя одного потока.** `Consumer` (PostgreSQL) и `CHIngest` (ClickHouse) подписаны на один топик `production-daily` в разных группах (`geopulse-consumer`, `geopulse-chingest`) — каждый читает полный поток, не мешая другому. Прямая запись из ingestion в две БД связала бы парсер с обеими схемами.
2. **Повторный импорт без дублей.** Импорт можно перезапускать (`docker compose run --rm ingestion`), потому что потребители идемпотентны: `ON CONFLICT DO NOTHING` в PostgreSQL и `ReplacingMergeTree` + `FINAL` в ClickHouse. Шина позволяет «переиграть» поток, не снимая данные.
3. **Изоляция ошибок.** Плохое сообщение не останавливает пайплайн: оно уезжает в `production-daily-dlq` с причиной, остальные обрабатываются.

### 4.1 Брокер

Один узел Apache Kafka 4.0.0 в режиме KRaft (`KAFKA_PROCESS_ROLES=broker,controller`), `CLUSTER_ID=MkU3OEVBNTcwNTJENDM2Qk`.

| Параметр | `docker-compose.yml` (локально) | `docker-compose.prod.yml` (сервер) |
| --- | --- | --- |
| Прослушиватели | `PLAINTEXT://0.0.0.0:29092`, `CONTROLLER://0.0.0.0:29093`, `EXTERNAL://0.0.0.0:9092` | `PLAINTEXT://0.0.0.0:29092`, `CONTROLLER://0.0.0.0:29093` |
| Advertised | `PLAINTEXT://kafka:29092`, `EXTERNAL://localhost:9092` | `PLAINTEXT://kafka:29092` |
| Порт наружу | `9092` (для запуска сервисов с хоста) | не публикуется |
| `KAFKA_NUM_PARTITIONS` | `1` | `3` |
| `KAFKA_DEFAULT_REPLICATION_FACTOR` | `1` | `1` |
| `KAFKA_AUTO_CREATE_TOPICS_ENABLE` | `true` | `true` |
| Лимит памяти | — | `768m`, `KAFKA_HEAP_OPTS=-Xmx384m` |

Локальная разработка подключается к `localhost:9092` (значение по умолчанию `Kafka:BootstrapServers` во всех `appsettings.json`), контейнеры — к `kafka:29092` (переопределяется переменной окружения `Kafka__BootstrapServers`).

### 4.2 Топики

| Топик | Кто пишет | Кто читает | Партиции |
| --- | --- | --- | --- |
| `production-daily` | `Ingestion.Service` (`--source volve`) | `Consumer` (группа `geopulse-consumer`), `CHIngest` (группа `geopulse-chingest`) | 3 в проде (`KAFKA_NUM_PARTITIONS`, `TOPIC_PARTITIONS=3` в `deploy.sh`), 1 в локальном compose |
| `production-daily-dlq` | `Consumer`, `CHIngest` | автоматических читателей нет — разбирается вручную (Kafka UI / `kafka-console-consumer`) | те же правила автосоздания |
| `sodir-ingest` | `Ingestion.Service` (`--source sodir`) | `SodirConsumerWorker` (группа `geopulse-sodir-consumer`), `SodirCHIngestWorker` (группа `geopulse-sodir-chingest`) | те же правила: 1 локально, 3 в проде |
| `sodir-ingest-dlq` | `SodirConsumerWorker`, `SodirCHIngestWorker` | автоматических читателей нет — разбирается вручную | те же правила автосоздания |

В каждом контуре топик данных один. Volve: все три типа событий (`well.registered`, `well.trajectory`, `production.daily`) идут в **один** топик `production-daily` — так их порядок внутри скважины гарантирован. SODIR: типы `sodir.wellbore`, `sodir.field.production.monthly`, `sodir.field.description`, `sodir.field`, `sodir.licence`, `sodir.wellbore.formation.top`, `sodir.licence.polygon`, `sodir.field.polygon` идут в `sodir-ingest`. `deploy.sh` создаёт все четыре топика идемпотентно (`--if-not-exists`).

**Кто создаёт топики данных.** Кроме `deploy.sh`, топики `production-daily` и `sodir-ingest` создают сами консьюмеры при старте (`GeoPulse.Messaging.TopicProvisioner`, вызывается из `Consumer`, `CHIngest`, `SodirConsumerWorker` и `SodirCHIngestWorker`): подписка на отсутствующий топик возвращает `UNKNOWN_TOPIC_OR_PARTITION`, а Kafka с KIP-361 не создаёт топик по запросу метаданных консьюмера — ни `KAFKA_AUTO_CREATE_TOPICS_ENABLE`, ни `allow.auto.create.topics` этого не исправляют. Поэтому порядок запуска «ingestion → консьюмеры» больше не обязателен: при первом старте топик создаётся с числом партиций из `Kafka:TopicPartitions` (по умолчанию 1) и `Kafka:ReplicationFactor` (по умолчанию 1), а если топик уже есть — логируется «уже существует». Топики `production-daily-dlq` и `sodir-ingest-dlq` появляются от продюсера DLQ при первом ошибочном сообщении.

### 4.3 Ключ сообщения и партиционирование

Ключ задаётся в `IngestionService.Publish`:

```csharp
var key = npdWellBoreCode.ToString(CultureInfo.InvariantCulture);
producer.Produce(topic, new Message<string, string> { Key = key, Value = value }, report => { ... });
```

* Ключ — строка с кодом ствола НПД (`npdWellBoreCode`), одинаковый для всех событий одной скважины.
* Kafka хэширует ключ, поэтому все события скважины попадают в одну партицию, а значит сохраняют порядок: `well.registered` → `well.trajectory` → `production.daily`. Это критично: `Consumer` и `CHIngest` резолвят `npdWellBoreCode → well_id` и без предварительной регистрации отправили бы запись в DLQ.
* Партиционирование по скважинам даёт параллелизм между скважинами (3 партиции в проде) при сохранении порядка внутри каждой скважины.
* DLQ использует тот же ключ (`Key = result.Message.Key`) — сообщения одной скважины лежат в одной партиции DLQ.

### 4.4 Конверт сообщения

Единый конверт для всех типов (`src/GeoPulse.Core/Events`): `eventType`, `schemaVersion`, `data`. Сериализация — `System.Text.Json` с `PropertyNamingPolicy = CamelCase`, `PropertyNameCaseInsensitive = true`; `DateOnly` пишется как `yyyy-MM-dd`. Текущая версия схемы — `EventTypes.SchemaVersion = 1`; событие с другой версией уезжает в DLQ с `reason = unknown.schemaVersion`.

```json
{
  "eventType": "production.daily",
  "schemaVersion": 1,
  "data": {
    "npdWellBoreCode": <int>,
    "date": "yyyy-MM-dd",
    "onStreamHrs": <double|null>,
    "avgDownholePressure": <double|null>,
    "avgDownholeTemperature": <double|null>,
    "avgDpTubing": <double|null>,
    "avgAnnulusPressure": <double|null>,
    "avgChokeSize": <double|null>,
    "avgWhp": <double|null>,
    "avgWht": <double|null>,
    "dpChokeSize": <double|null>,
    "oilVol": <double|null>,
    "gasVol": <double|null>,
    "waterVol": <double|null>,
    "waterInjectionVol": <double|null>
  }
}
```

**Событие `well.registered`** (`WellRegisteredEvent` → `WellRegisteredData`):

| Поле | Тип | Источник в Excel |
| --- | --- | --- |
| `npdWellBoreCode` | `int` | `NPD_WELL_BORE_CODE` |
| `name` | `string` | `NPD_WELL_BORE_NAME`, иначе `WELL_BORE_CODE`, иначе сам код |
| `field` | `string` | `NPD_FIELD_NAME` |
| `type` | `string` | самое частое значение `WELL_TYPE` по всем строкам скважины |

**Событие `well.trajectory`** (`TrajectoryEvent` → `TrajectoryData`):

| Поле | Тип | Источник |
| --- | --- | --- |
| `npdWellBoreCode` | `int` | сопоставление каталога ствола с именем из Excel |
| `tdMd`, `tdTvd` | `double?` | строки `Bottom Hole MD:` / `Bottom Hole TVD:` заголовка файла |
| `points[]` | массив `TrajectoryPointData` | таблица после `SURVEY LIST` |
| `points[].md`, `.tvd`, `.inclination`, `.azimuth` | `double` | колонки MD, TVD, Inc, Azim |
| `points[].easting`, `.northing` | `double` | `UTM E/W`, `UTM N/S` (ED50 / UTM 31N) |

Событие содержит полный набор замеров ствола в одном сообщении (а не по одному на замер) — на реальном датасете это порядка сотни замеров на скважину.

### 4.5 Гарантии доставки и коммиты

* Продюсер (`IngestionService`) — `producer.Produce(...)` с колбэком и финальным `producer.Flush(TimeSpan.FromSeconds(30))`; ошибка доставки только логируется.
* Консьюмеры — `EnableAutoCommit = false`, `AutoOffsetReset = Earliest`. Оффсет коммитится **после** успешной обработки сообщения (или отправки в DLQ): `consumer.Commit(result)`, а накопленный батч сбрасывается `consumer.Commit()` перед простоем.
* Простой топика определяется по `consumer.Consume(TimeSpan.FromMilliseconds(250))` → `null`: в этот момент накопленный батч добычи сбрасывается в БД, чтобы остаток не зависел от размера батча.
* Практическое следствие: повторная доставка сообщения (at-least-once) безопасна — PostgreSQL отсекает дубли по уникальным ключам, ClickHouse — по `ReplacingMergeTree` при чтении `FINAL`.

### 4.6 DLQ: формат и причины

Оба консьюмера отправляют в `production-daily-dlq` **оригинальное тело и ключ** сообщения (без переупаковки) и добавляют два заголовка:

| Заголовок | Значение |
| --- | --- |
| `reason` | одна из констант `DlqReasons` |
| `source-topic` | имя топика, откуда пришло сообщение |

Причины (`src/GeoPulse.Core/Events/DlqReasons.cs`):

| `reason` | Смысл |
| --- | --- |
| `well.not.found` | скважина не найдена в PostgreSQL `wells` (Consumer) |
| `unknown.well` | код ствола не разрешён в `well_id` (CHIngest) |
| `invalid.event` | событие распознано, но обработать нельзя (fallback) |
| `empty.message` | пустое или пробельное тело |
| `unparseable.json` | тело не является JSON |
| `unknown.schemaVersion` | `schemaVersion` не равен поддерживаемому |
| `missing.data` | `data` отсутствует (`null`) |
| `unparseable.well.event` / `unparseable.daily.event` / `unparseable.trajectory.event` | JSON валиден, но не соответствует ожидаемой форме события |
| `unparseable.sodir.licence.polygon` / `unparseable.sodir.field.polygon` (и прочие `unparseable.sodir.*`) | событие SODIR валидно по конверту, но не десериализуется в ожидаемую форму |
| `unknown.eventType:<значение>` | неизвестный `eventType` (формируется `DlqReasons.UnknownEventTypeFor`) |

Список причин общий для обоих сервисов — одна и та же ситуация помечается одинаково независимо от того, кто её обнаружил.

## 5. Топология запуска

**Локально (`docker-compose.yml`)** — 8 сервисов: `postgres` (5432), `clickhouse` (8123, 9000), `qdrant` (6333 HTTP, 6334 gRPC), `kafka` (9092, healthcheck), `kafka-ui` (8080), `consumer`, `chingest` и `webapi` (5146). Все три .NET-сервиса собираются из локальных исходников (`build:`), учётные данные зашиты в сам файл (`geopulse`/`geopulse`, БД `geopulse_core` и `gp`), `.env` не нужен; сервисы стартуют по `depends_on: service_healthy` (postgres/clickhouse/kafka/qdrant). `ingestion` — единственный контейнер импорта (профиль `init`, в `up -d` не входит): `docker compose --profile init run --rm ingestion [--source volve|sodir|all]`, по умолчанию Volve; альтернативно импорт запускается с хоста (`dotnet run --project src/GeoPulse.Ingestion.Service -- --source all`). `caddy` в локальный compose **не входит** — TLS локально не нужен.

**Прод (`docker-compose.prod.yml`)** — 8 постоянных сервисов: `postgres`, `kafka`, `clickhouse`, `qdrant`, `consumer`, `chingest`, `webapi`, `caddy`; плюс одноразовый `ingestion` в профиле `init` (образ `geopulse-ingestion`, контур выбирается аргументом `--source volve|sodir|all`). Наружу опубликованы только 80/443 у Caddy; `postgres`, `kafka`, `clickhouse`, `qdrant` и `webapi` портов не публикуют. Образы приложения — `ghcr.io/${OWNER}/geopulse-*:${DOCKER_TAG}`.

Внутренние адреса, к которым обращаются сервисы: `postgres:5432`, `kafka:29092`, `clickhouse:8123`, `qdrant:6334` (gRPC; HTTP — 6333), `webapi:5146`.

## 6. Подтверждённые факты

1. **Партиции `production-daily` и `sodir-ingest`.** В `docker-compose.yml` `KAFKA_NUM_PARTITIONS: 1`, в `docker-compose.prod.yml` — `3`; `deploy.sh` создаёт все четыре топика с `TOPIC_PARTITIONS=3` (`--partitions 3`). Эталоном для прода считается 3 партиции; локальная разработка использует 1 (это же значение по умолчанию `Kafka:TopicPartitions`, применяемое `TopicProvisioner`, если топик ещё не создан `deploy.sh`). Разница осознанная, а не ошибка.
2. **Контрольные числа пайплайна подтверждены.** После полного прогона ingestion на локальном стенде: `GET /api/Analytics/summary` → `totalOilVol = 10 037 080.61`, `totalDays = 15 634`; `GET /api/Analytics/monthly` по всем 7 скважинам — 526 агрегатов (по скважине 5351 — 104 строки). Значения совпали с прежними `gp.monthly_production` (см. `docs/decisions.md`, ADR-018).
3. **`kafka-ui` — только локально.** В прод-стек `kafka-ui` не входит намеренно; разбор DLQ на сервере выполняется вручную через `kafka-console-consumer.sh` (команда — в `docs/runbook.md`, раздел 1).
4. **Таблиц PostgreSQL — 6.** Реализовано шесть таблиц: `wells`, `daily_production`, `well_locations`, `well_trajectories`, `well_trajectory_meta`, `sodir_wellbores`. Ранее существовавшая `analytics.monthly_production` удалена как неиспользуемая (миграция `DropUnusedAnalyticsMonthlyProduction`). Дополнительные сущности исходного набора Volve (отчёты бурения, перфорации, керн) не импортируются — осознанное ограничение текущего контура.
5. **Ретраев и алертов DLQ нет.** Автоматического реплея/переупаковки DLQ и алертов по её размеру в коде нет; сообщения разбираются вручную (пункт 3). Реплей и алертинг зафиксированы как кандидаты на доработку в `docs/architecture-audit.md`.

## 7. Контур SODIR (справочные данные + RAG)

Параллельно контуру Volve добавлен отдельный поток открытых данных SODIR (`data/sodir/`). Он **не пересекается** с `production-daily` и прогнозами:

```
data/sodir/*.csv ─▶ GeoPulse.Ingestion.Service --source sodir (one-shot, profiles: init)
                        │ ED50→WGS84, публикация
                        ▼
                  Kafka "sodir-ingest" (+ "sodir-ingest-dlq")
                        ├─▶ SodirConsumerWorker (в GeoPulse.Consumer) ─▶ PostgreSQL sodir_wellbores
                        └─▶ SodirCHIngestWorker (в GeoPulse.CHIngest)
                                ├─▶ ClickHouse gp.field_production_monthly
                                └─▶ Qdrant geopulse_docs (эмбеддинги 1024d)
```

| Элемент | Роль |
| --- | --- |
| `GeoPulse.Ingestion.Service` (`Sodir/`) | парсит табличные CSV (`wellbore_*`, `field_production_monthly`, `field_description`, `field`, `licence`, `wellbore_formation_top`) и геометрии (`map_licences.csv`, `map_fields.csv`); координаты ED50 → WGS84; WKT → GeoJSON (`WktGeoJson`), активные лицензии по `prlStatus == ACTIVE` сливаются по `prlNpdidLicence` в `MultiPolygon`; публикует `sodir.wellbore`, `sodir.field.production.monthly`, `sodir.field.description`, `sodir.field`, `sodir.licence`, `sodir.wellbore.formation.top`, `sodir.licence.polygon`, `sodir.field.polygon` в `sodir-ingest`. Запуск: `--source sodir` (или `--source all` вместе с Volve) |
| `SodirConsumerWorker` | второй hosted service в `GeoPulse.Consumer`; upsert `sodir_wellbores` (`ON CONFLICT (npd_well_bore_code) DO UPDATE`), справочников `sodir_fields` / `sodir_licences` / `sodir_wellbore_formation_tops` и геометрий (`geometry_geojson jsonb` — при конфликте обновляется только геометрия) |
| `SodirCHIngestWorker` | второй hosted service в `GeoPulse.CHIngest`; пишет `gp.field_production_monthly` (`ReplacingMergeTree`), описания чанкует и индексирует в Qdrant; события геометрий `sodir.*.polygon` только подтверждает |
| `GeoPulse.AI` | общие AI-абстракции: `IChatClient`, `IEmbeddingGenerator<string, Embedding<float>>` (Microsoft.Extensions.AI, OpenAI-совместимые endpoint'ы), `Qdrant.Client` |

- **Векторное хранилище — Qdrant** (коллекция `geopulse_docs`, 1024 dims — мультиязычная `bge-m3`, payload-индекс на `content`). PointId — детерминированный UUID от `"{fldNpdidField}:{heading}:{chunkIndex}"`, читаемый `source_ref` хранится в payload для идемпотентных upsert.
- **AI-провайдеры**: локально — Ollama (`qwen3:8b`, `bge-m3`, профиль `local-ai`, ROCm); в проде — DeepSeek (`deepseek-chat`) + настраиваемый OpenAI-совместимый embedding (`AI:Embedding:*`, по умолчанию `bge-m3`, 1024 измерения).
- **Новые эндпоинты**: `GET /api/documents/search`, `POST /api/documents/ask` (RAG по описаниям месторождений); `GET /api/sodir/licences` и `GET /api/sodir/fields` (GeoJSON `FeatureCollection`, WGS84).
- **Слои SODIR на карте**: `web/` рисует лицензии и контуры месторождений двумя переключаемыми слоями Leaflet (пейны `licences`/`fields` ниже скважин, по умолчанию выключены).

Последняя сверка с кодом: 2026-12-15
