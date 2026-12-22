# Архитектура GeoPulse

Документ описывает фактическую архитектуру решения — только то, что реализовано в коде.

**Файлы-источники для этого раздела**

| Файл | Что взято |
| --- | --- |
| `docker-compose.yml`, `docker-compose.prod.yml` | состав сервисов, образы, порты, тома, healthcheck'и, лимиты памяти |
| `deploy.sh`, `scripts/bootstrap-server.sh` | порядок запуска, миграции, создание топиков, health-check |
| `src/GeoPulse.Ingestion.Service/IngestionService.cs`, `TrajectoryParser.cs`, `Sodir/*.cs`, `Reports/*.cs`, `appsettings.json` | источник данных, что и в каком порядке публикуется |
| `src/GeoPulse.Consumer/ProductionConsumerService.cs`, `Program.cs` | чтение Kafka, SQL-запись в PostgreSQL, DLQ |
| `src/GeoPulse.CHIngest/CHIngestService.cs` | DDL ClickHouse, чтение Kafka, резолв `npdWellBoreCode → well_id` |
| `src/GeoPulse.Messaging/*` (`EventClassifier`, `DlqPublisher`) | единый разбор сообщений и формат DLQ для обоих читателей |
| `src/GeoPulse.ClickHouse/ClickHouseSchema.cs` | DDL базы `gp` и её таблиц — один источник для CHIngest |
| `src/GeoPulse.Infrastructure/WellIds/WellIdCache.cs` | резолв `npdWellBoreCode → well_id` с кэшем (общий для Consumer и CHIngest) |
| `src/GeoPulse.WebAPI/Analytics/*`, `Reports/*`, `Health/*`, контроллеры | что читает API, из какого хранилища |
| `src/GeoPulse.Mcp/*` (`Mcp/GeopulseToolSet.cs`, `Mcp/ServiceCollectionExtensions.cs`, `Tools/*.cs`, `OneC/*.cs`, `Options/OneCOptions.cs`, `Ports/*.cs`, `Telemetry/McpToolTelemetry.cs`) | 14 MCP-инструментов (12 read-only + 2 черновика заявок 1C), `IOneCClient` (`OneCClient` / `MockOneCClient`), порты Hexagonal, `AddGeoPulseMcp` |
| `src/GeoPulse.WebAPI/Mcp/*`, `Observability/GeoPulseMeterBridge.cs`, `Program.cs` | адаптеры MCP-портов, `MapMcp("/mcp")`, `/metrics` и мост метрик RAG/MCP в Prometheus |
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
    SCON -->|"ON CONFLICT DO UPDATE"| SODIR_PG[(PostgreSQL<br/>sodir_wellbores / sodir_fields / sodir_licences / sodir_wellbore_formation_tops / well_locations)]
    SCHI -->|"ReplacingMergeTree"| SODIR_CH[(ClickHouse<br/>gp.field_production_monthly)]
    SCHI -->|"чанкинг + эмбеддинги 1024d"| QD[(Qdrant<br/>geopulse_docs)]

    API[GeoPulse.WebAPI] -->|"скважины, суточная добыча, траектории"| PG
    API -->|"RAG /api/documents/*"| QD
    API -->|"эмбеддинги /v1/embeddings"| EMB[embeddings<br/>llama.cpp + bge-m3-Q4_K_M]
    API -->|"function invocation: 14 MCP tools (12 read-only + 2 draft)"| MCP[GeoPulse.Mcp]
    MCP -->|"порты GeoPulse (PG/ClickHouse/ForecastService)"| PG
    MCP --> CH
    MCP -->|"HTTP-сервис /hs/ (GET + POST черновика) или OData GET: allow-list, $top ≤ 20, 5s"| ONEC["1C:Enterprise<br/>или MockOneCClient"]
    MCPCLIENT["внешний MCP-клиент<br/>(Claude Desktop / Cursor / Cline)"] -->|"POST /mcp<br/>Streamable HTTP/SSE"| API
    WEB["web/ — Leaflet + ECharts<br/>(статика из WebAPI)"] -->|"fetch /api/*"| API
    CADDY[Caddy] -->|"reverse_proxy webapi:5146"| API
    PROM[Prometheus] -->|"scrape /metrics"| API
```

Текстовый эквивалент — в `README.md` (раздел «Архитектура»); здесь диаграмма не дублируется.

## 2. Сервисы: что читает, что пишет, зачем существует

| Сервис | Читает | Пишет | Зачем существует |
| --- | --- | --- | --- |
| `GeoPulse.Ingestion.Service` | Volve: Excel `data/Volve_Production_data/Volve production data.xlsx` (лист `Daily Production Data`), текстовые файлы `data/Volve_Well_technical_data/WellWellbore/**/*_ACTUAL`; SODIR: CSV `data/sodir/*.csv`; отчёты: PDF/TXT в `data/volve_reports` и `docs/*.md` | Kafka: Volve → `production-daily`, SODIR и `report.document` → `sodir-ingest` | Единственное место, где разбираются «сырые» датасеты Volve/SODIR и текстовые отчёты Volve. В БД не пишет вообще: его задача — превратить файлы в события. Контур выбирается флагом `--source` (`volve`, `sodir`, `reports` или `all`; по умолчанию `volve`), поэтому CI и существующие команды работают без изменений. Запускается одноразово (`profiles: ["init"]` в обоих compose-файлах, `docker compose run --rm ingestion [--source ...]`). |
| `GeoPulse.Consumer` | Volve: Kafka `production-daily` (группа `geopulse-consumer`), `Kafka:BatchSize` (по умолчанию 500); SODIR: `sodir-ingest` (группа `geopulse-sodir-consumer`, второй hosted service `SodirConsumerWorker`) | PostgreSQL: `wells` (upsert по `npd_well_bore_code`), `daily_production` (`ON CONFLICT (well_id, date) DO NOTHING`), `well_trajectories` (`ON CONFLICT (well_id, md) DO NOTHING`), `well_trajectory_meta` (upsert по `well_id`), `sodir_wellbores` (`ON CONFLICT (npd_well_bore_code) DO UPDATE`), `sodir_fields` / `sodir_licences` (справочники и геометрия `geometry_geojson jsonb`, `ON CONFLICT DO UPDATE`), `sodir_wellbore_formation_tops`, `well_locations` (SODIR, `source_system = 'sodir'`, upsert по `(source_system, external_id)`); Kafka `production-daily-dlq` / `sodir-ingest-dlq` | «Точечное» хранилище: на старте сам применяет EF Core миграции (`db.Database.MigrateAsync`), затем идемпотентно переносит события в PostgreSQL. |
| `GeoPulse.CHIngest` | Volve: Kafka `production-daily` (группа `geopulse-chingest`), PostgreSQL `wells` через общий `WellIdCache` (первый запрос читает справочник целиком, промах уточняется точечным `SELECT id`); SODIR: `sodir-ingest` (группа `geopulse-sodir-chingest`, второй hosted service `SodirCHIngestWorker`) | ClickHouse: `gp.wells`, `gp.production_daily`, `gp.field_production_monthly` (движок `ReplacingMergeTree`); Qdrant `geopulse_docs` (чанкинг описаний/отчётов + эмбеддинги); Kafka `production-daily-dlq` / `sodir-ingest-dlq` | Второй независимый читатель того же топика: складывает сырые суточные события в колоночную БД для аналитики; SODIR-контур пишет помесячную добычу в ClickHouse, индексирует описания месторождений и текстовые отчёты Volve в Qdrant. События `well.trajectory` распознаёт, но в ClickHouse не пишет (геометрия — не таймсерия). Схему создаёт через `ClickHouseSchema.EnsureAsync`. |
| `GeoPulse.WebAPI` | PostgreSQL: `wells`, `well_locations`, `well_trajectory_meta`, `daily_production`, `well_trajectories`, `sodir_licences` / `sodir_fields` (геометрии `geometry_geojson`); ClickHouse `gp.production_daily FINAL` (помесячные суммы считаются на лету, `GROUP BY well_id, year, month`) | Ничего (read-only); отдаёт статику `web/` (`UseStaticFiles`), `/swagger` и GeoJSON слоёв SODIR (`GET /api/sodir/licences`, `GET /api/sodir/fields`, `GET /api/sodir/wellbores`) | Единая точка входа для клиента: REST API + раздача фронтенда. |
| `GeoPulse.Mcp` (библиотека в процессе `WebAPI`, отдельного контейнера нет) | PostgreSQL (`wells`, `sodir_fields`, `sodir_wellbores`, `sodir_licences`, `sodir_wellbore_formation_tops` через репозитории `GeoPulse.Core` и порты чтения объектов), ClickHouse (`gp.production_daily`, `gp.field_production_monthly` через порты, реализованные в `WebAPI`), существующий `ForecastService` (ONNX); 1C:Enterprise по HTTP-сервису (`/hs/geopulse/stock`, `/hs/geopulse/orders`) или OData HTTP GET | Непроведённые черновики заявок в 1C (`POST /hs/geopulse/orders`: `Status = "Черновик"`, `Posted = false`); в mock-режиме — in-memory список черновиков | 14 инструментов (12 read-only + 2 черновика заявок) для LLM и внешних MCP-клиентов; in-process MCP-сервер (`/mcp`, Streamable HTTP/SSE); 1C-интеграция с allow-list, HITL-черновиками и mock-фолбэком. Подробно — раздел 2.3. |
| `postgres` (`postgres:17-alpine`) | — | — | Точечные данные, справочники, уникальные ограничения. |
| `clickhouse` (`clickhouse/clickhouse-server:24.8`) | — | — | Сырые суточные события; помесячная аналитика агрегируется из них на лету. |
| `qdrant` (`qdrant/qdrant:latest`, gRPC 6334 / HTTP 6333) | — | — | Векторное хранилище RAG: коллекция `geopulse_docs` (1024 измерения, Cosine). Только внутренняя сеть, порты наружу не публикуются. |
| `embeddings` (`ghcr.io/ggml-org/llama.cpp:server`, `/v1/embeddings` на 8080) | — | — | Самостоятельный CPU-эмбеддер RAG: `bge-m3-Q4_K_M.gguf` (1024 dims, `--pooling cls`), `mem_limit: 550m`. Веса (~420 МиБ) скачиваются один раз в том `embeddings_data` при первом старте. Только внутренняя сеть (`chingest`/`webapi` ходят на `http://embeddings:8080/v1`). В локальном `docker-compose.yml` его нет — там Ollama (профиль `local-ai`). |
| `kafka` (`apache/kafka:4.0.0`, один узел KRaft: `KAFKA_PROCESS_ROLES=broker,controller`) | — | — | Шина между импортом и двумя читателями. |
| `kafka-ui` (`provectuslabs/kafka-ui:latest`, порт 8080) | — | — | Только локальная разработка (`docker-compose.yml`); в прод-стек не входит. |
| `caddy` (`caddy:2.8-alpine`) | — | — | Единственный контейнер, смотрящий наружу (80/443): TLS Let's Encrypt для `DOMAIN` плюс резервный вход по `http://{$FALLBACK_IP}`. Проксирует всё на `webapi:5146`. |

### 2.1 Почему ingestion не пишет в БД

`IngestionService` вообще не содержит ссылки на `GeoPulse.Infrastructure` (см. `GeoPulse.Ingestion.Service.csproj` — `GeoPulse.Core`, `GeoPulse.Messaging` (только `KafkaTelemetry`), `Confluent.Kafka`, `ExcelDataReader`). Это осознанное разделение: парсер знает только формат файлов и формат событий, а схему БД знают потребители. Отсюда же следует, что повторный запуск ingestion безопасен и не требует миграций.

### 2.2 Общие библиотеки (без дублирования между сервисами)

| Библиотека | Что внутри | Кто использует |
| --- | --- | --- |
| `GeoPulse.Messaging` | `EventClassifier` (разбор конверта: `eventType`/`schemaVersion`, десериализация данных, причина отбраковки) и `DlqPublisher` (публикация в DLQ с заголовками `reason`/`source-topic`) | `Consumer`, `CHIngest` |
| `GeoPulse.ClickHouse` | `ClickHouseSchema`: DDL базы `gp` и трёх таблиц + идемпотентное `EnsureAsync` | `CHIngest`, `WebAPI` (имена таблиц), тесты |
| `GeoPulse.Infrastructure/WellIds` | `WellIdCache` — реализация `IWellIdResolver` (кэш положительных результатов, промах уточняется запросом) | `Consumer`, `CHIngest` |
| `GeoPulse.Mcp` | `GeopulseToolSet` — 14 инструментов (12 read-only + 2 черновика заявок) как `AIFunction` и `McpServerTool`; `IOneCClient` (`OneCClient` / `MockOneCClient`), порты и `AddGeoPulseMcp()`; `McpToolTelemetry`. Полный каталог инструментов и 1C — раздел 2.3. | `WebAPI` (адаптеры портов — `src/GeoPulse.WebAPI/Mcp/*`), тесты |

До выноса этих библиотек `Classify`, публикация в DLQ, DDL ClickHouse и резолв `well_id` были скопированы в двух сервисах; одна и та же ситуация могла помечаться в DLQ по-разному. `GeoPulse.Mcp` выделена по тому же принципу: инструменты и 1C-клиент живут в отдельной библиотеке, а доступ к данным `WebAPI` получает через порты (раздел 2.3).

### 2.3 MCP-сервер (`GeoPulse.Mcp`) и интеграция с 1C:Enterprise

`GeoPulse.Mcp` — библиотека (отдельного контейнера нет), подключаемая в `WebAPI` вызовом `AddGeoPulseMcp(builder.Configuration)` (`src/GeoPulse.Mcp/Mcp/ServiceCollectionExtensions.cs`). Один и тот же набор методов используется в двух ролях: как `AIFunction` (function invocation в `IChatClient`) и как `McpServerTool` для внешних MCP-клиентов (`GeopulseToolSet`: `AIFunctionFactory` → `McpServerTool.Create`). Из 14 инструментов первые двенадцать помечены `ReadOnly = true`, а два create-инструмента — `ReadOnly = false`, так как создают непроведённые черновики заявок в 1C.

| Инструмент (MCP tool name) | Что возвращает | Источник данных |
| --- | --- | --- |
| `get_wells_by_field` | `WellFieldSummary`: число скважин и разбивки `ByStatus`/`ByCategory`/`ByOperator`; параметр `source` — `auto`/`volve`/`sodir` | Volve — `IWellRepository.GetAllAsync` (категория = `Type`, статус/оператор `n/a`); SODIR — `ISodirWellboreRepository.GetByFieldAsync` |
| `get_production_metrics` | `ProductionMetrics`: накопленные нефть/газ/вода, обводнённость, активный период, помесячные точки | `wellCode` (Volve) → `IWellRepository.GetByNpdWellBoreCodeAsync` + `IProductionMetricsService` (ClickHouse `gp.production_daily` через `IMonthlyProductionReader`); `field` (SODIR) → `ISodirProductionReader` (ClickHouse `gp.field_production_monthly`) |
| `get_production_forecast` | `ProductionForecastSummary`: ОИЗ, накопленная добыча на отсечке, экономический предел, темпы падения, `Qi`/`B`, MAPE; `mode` — `current` или `retro` (по умолчанию `retro`), `wellId = null` — прогноз по месторождению | порт `IProductionForecastService` → адаптер над существующим `ForecastService` (ONNX) |
| `get_wellbore_info` | `WellboreInfo`: ствол (`WellboreName`, `WellName`, `Field`, `Discovery`, `ProductionLicence`, `Operator`, `Status`, `Purpose`, `Content`, `WellType`, `Category`), глубины (`WaterDepth`, `TotalDepthMd`, `FinalVerticalDepthTvd`), буровая установка, даты `EntryDate`/`CompletionDate` и до 15 горизонтов `FormationTops` (`sodir_wellbore_formation_tops` по возрастанию `TopDepth`) | порт `ISodirWellboreReader` → адаптер `SodirWellboreReader` (PostgreSQL `sodir_wellbores` + `sodir_wellbore_formation_tops`): поиск по имени `WellboreName`/`WellName` (точное совпадение, затем вхождение с ранжированием) или по `NpdWellBoreCode`, если запрос числовой |
| `get_licence_info` | `LicenceInfo`: лицензия (`Name`, `LicensingActivityName`, `MainArea`, `Status`, `Stratigraphical`, `DateGranted`, `DateValidTo`, `OriginalArea`, `CurrentArea`, `PhaseCurrent`, `PartitionFrom`), оператор, число стволов, различные `Fields`/`Discoveries` и выборка имён стволов | порт `ISodirLicenceReader` → адаптер `SodirLicenceReader` (PostgreSQL `sodir_licences` + `sodir_wellbores` по `ProductionLicence`): нормализованное имя (`1174 S`, `PL 1174 S`, `1283`, `PL 1283`, `001` = `1`) или `NpdidLicence`, если запрос числовой |
| `get_sodir_fields_summary` | `SodirFieldsSummary`: всего месторождений, разбивка по районам (North Sea / Norwegian Sea / Barents Sea), `ProducingCount`/`ShutInCount`/`OtherStatusCount` и `TopFields` (до 15) | порт `ISodirCatalogReader` → адаптер `SodirCatalogReader` (PostgreSQL `sodir_fields`); нормализация `MainArea` и статусов |
| `get_sodir_licences_summary` | `SodirLicencesSummary`: всего/активных/неактивных лицензий, разбивка по районам, `TopOperators`/`TopActiveOperators` и список `Licences` (до 15, сначала активные) | порт `ISodirCatalogReader` → адаптер `SodirCatalogReader` (PostgreSQL `sodir_licences` + операторы связанных `sodir_wellbores` по `ProductionLicence`) |
| `list_volve_wells` | `VolveWellSummary[]`: `WellId`, `NpdWellBoreCode`, `Name`, `Field`, `Type` (`OP`/`WI`), `Status` (producing/injection, выведен из типа) | `IWellRepository.GetAllAsync` (PostgreSQL `wells`) |
| `get_well_trajectory_summary` | `WellTrajectorySummary`: число замеров, максимумы MD/TVD/инклинометра, координаты устья и забоя в WGS84 | `IWellRepository.GetByNpdWellBoreCodeAsync` + `IWellTrajectoryRepository.GetByWellIdAsync`; конвертация ED50/UTM31N → WGS84 через `CoordinateTransform` |
| `generate_production_report` | `ProductionReportLink`: валидированная относительная ссылка `/api/Reports/monthly.xlsx`, `/api/Reports/monthly.csv` или `/api/Reports/wells/{npdWellBoreCode}.xlsx`, `Label` для кнопки и краткое описание листов/формата | без запроса к БД: валидация `scope` (`field`/`well`), `npdWellBoreCode` и `format` (`xlsx`/`csv`; CSV только для field) |
| `get_1c_warehouse_stock` | `WarehouseStockItem[]`: код, наименование, категория (ESP/tubing/valves), единица, остаток, резерв, склад, привязка к скважине/полю | `IOneCClient.GetWarehouseStockAsync` (1C HTTP-сервис `/hs/geopulse/stock` или OData `Catalog_WarehouseStock`) либо `MockOneCClient` |
| `get_1c_maintenance_orders` | `MaintenanceOrder[]`: номер, дата, тип (workover/procurement), статус, скважина/поле, оборудование, количество, приоритет | `IOneCClient.GetMaintenanceOrdersAsync` (1C HTTP-сервис `/hs/geopulse/orders` или OData `Document_MaintenanceOrder`) либо `MockOneCClient` |
| `create_1c_issue_request` (`ReadOnly = false`) | `MaintenanceOrder`: созданный непроведённый черновик заявки на выдачу (`OrderType = issue`, `Status = "Черновик"`, `Posted = false`) | `IOneCClient.CreateMaintenanceOrderAsync("issue", ...)` → `POST /hs/geopulse/orders` (на стороне 1C — `Док.Записать(РежимЗаписиДокумента.Запись)`) либо `MockOneCClient` |
| `create_1c_purchase_request` (`ReadOnly = false`) | `MaintenanceOrder`: созданный непроведённый черновик заявки на закупку (`OrderType = procurement`, `Status = "Черновик"`, `Posted = false`) | `IOneCClient.CreateMaintenanceOrderAsync("procurement", ...)` → `POST /hs/geopulse/orders` либо `MockOneCClient` |

**Интеграция с 1C** (`src/GeoPulse.Mcp/OneC`, `Options/OneCOptions.cs`, секция конфигурации `OneC`):

- `IOneCClient` — порт 1C; `OneCClient` двухрежимный. Если `OneC:BaseUrl` содержит `/hs/` (например `http://host/geopulse_erp/hs/geopulse`), используется собственный HTTP-сервис 1C: `GET /stock`, `GET /orders` (фильтрация на клиенте) и `POST /orders` для создания черновика; иначе — OData HTTP `GET` с allow-list сущностей (`OneCClient.AllowedEntitySets`: `Catalog_WarehouseStock`, `Document_MaintenanceOrder`), фиксированными `$select`-константами, `$top` 1..20 (по умолчанию 20), таймаутом 1..5 с (по умолчанию 5 с), экранированием `'` в `$filter` и авторизацией Bearer или Basic. Парсер ответа принимает и OData-обёртку `{"value":[...]}`, и корневой JSON-массив `[...]`; `HttpRequestException` и `TaskCanceledException` превращаются в структурированные сообщения `1C недоступна: ...`, а `FunctionInvokingChatClient.IncludeDetailedErrors = true` доносит их до модели.
- **Human-in-the-Loop.** `create_1c_issue_request` и `create_1c_purchase_request` создают только непроведённые черновики: `Status = "Черновик"`, `Posted = false`; в 1C HTTP-сервис пишет документ через `Док.Записать(РежимЗаписиДокумента.Запись)` (без проведения), а OData-режим создание документов не поддерживает (`NotSupportedException`). Проведение остаётся за человеком.
- Если `OneC:BaseUrl` пуст (`OneCOptions.IsConfigured == false`), DI регистрирует потокобезопасный in-memory `MockOneCClient`: остатки Volve `ППД-001` (Qty=0), `ГЛК-001` (Qty=3), `УЗ-001` (Qty=2), заявки и список черновиков под lock — демо-стенд и локальная разработка работают без реальной 1C. В прод-стеке (`docker-compose.prod.yml`) `ONEC_BASE_URL` по умолчанию пуст, поэтому продакшен без реальной 1C автоматически использует mock и не добавляет контейнеров в бюджет 3 ГБ RAM.
- В прод-стеке (`docker-compose.prod.yml`) настройки передаются переменными `OneC__BaseUrl`, `OneC__Username`, `OneC__Password`, `OneC__Token`, `OneC__TimeoutSeconds: "5"`, `OneC__Top: "20"` (в `.env` — `ONEC_BASE_URL`, `ONEC_USERNAME`, `ONEC_PASSWORD`, `ONEC_TOKEN`). Для реальной 1C укажите `ONEC_BASE_URL` с путём до HTTP-сервиса (`.../hs/geopulse`) или OData.

**Порты и адаптеры (без циклической зависимости).** `GeoPulse.Mcp` ссылается только на `GeoPulse.Core` и `GeoPulse.AI` (см. `GeoPulse.Mcp.csproj`) и не знает о `WebAPI`; доступ к данным идёт через порты `IProductionMetricsService`, `IProductionForecastService`, `ISodirProductionReader`, `ISodirWellboreReader`, `ISodirLicenceReader`, `ISodirCatalogReader` (`src/GeoPulse.Mcp/Ports`). Их реализации — адаптеры `src/GeoPulse.WebAPI/Mcp/*` поверх существующих `IMonthlyProductionReader`, `ForecastService` и `CoreDbContext` (`sodir_fields`, `sodir_wellbores`, `sodir_licences`, `sodir_wellbore_formation_tops`); они регистрируются в `Program.cs` как singleton и резолвят scoped-сервисы через `IServiceScopeFactory`. Направление зависимостей — `WebAPI → Mcp → Core/AI`, поэтому цикла `WebAPI → Mcp → WebAPI` нет.

**Эндпоинт `/mcp`.** `AddGeoPulseMcp` вызывает `AddMcpServer().WithHttpTransport()`, а `Program.cs` мапит `app.MapMcp("/mcp")` — Streamable HTTP/SSE (JSON-RPC) для внешних MCP-клиентов (Claude Desktop, Cursor, Cline). Явный паттерн обязателен: в `ModelContextProtocol.AspNetCore` 2.4.1 дефолтный pattern у `MapMcp` — пустая строка; маппинг стоит до статики и фолбэков, поэтому `POST /mcp` (`initialize`) отвечает 200, а не 404 (закреплено тестом `McpEndpointRouteTests`).

**Tool Calling в RAG.** `DocumentsController` получает `IEnumerable<AIFunction>` (14 инструментов) и передаёт в `ChatOptions.Tools` только инструменты, релевантные лёгкому интенту (`DocumentsController.ResolveIntent`): `OneC` — 5 инструментов (4 инструмента 1C + `get_wells_by_field`); `ReportAndForecast` — `generate_production_report`, `get_production_forecast`, `get_production_metrics`, `list_volve_wells`, `get_wells_by_field`; `CatalogAndMap` — `get_sodir_fields_summary`, `get_sodir_licences_summary`, `get_wells_by_field`, `get_wellbore_info`, `get_licence_info`, `get_production_metrics`; иначе базовый набор из 5 (`get_wells_by_field`, `get_production_metrics`, `get_production_forecast`, `list_volve_wells`, `get_well_trajectory_summary`). При пустой выдаче Qdrant инструменты всё равно передаются (кроме чистого приветствия), чтобы аналитические/каталожные вопросы могли обратиться к PostgreSQL/ClickHouse. `IChatClient` собирается в `GeoPulse.AI/ServiceCollectionExtensions.cs` с `.UseFunctionInvocation(configure: functionClient => { functionClient.MaximumIterationsPerRequest = 3; functionClient.IncludeDetailedErrors = true; })` — не более 3 итераций вызова инструментов на запрос (`POST /api/documents/ask`), защита от зацикливания и контроль расхода токенов; ошибки инструментов (например, недоступность 1C) доносятся до модели, а не скрываются за `"Error: Function failed."`. Для 1C-интента векторный поиск Qdrant полностью пропускается (`topK = 0`, embedding не вызывается, `sources` пуст — нерелевантные чанки не попадают ни в промпт, ни в UI), используется компактный `OneCSystemPrompt`, который требует в том же ходе довести сценарий «остаток → черновик» до вызова `create_1c_purchase_request` (остаток = 0) или `create_1c_issue_request` (остаток > 0) и указать точный номер черновика, код оборудования, количество и статус «Черновик» с префиксом `[1С]`, а при `AI:Chat:DisableThinking = true` выставляется `ReasoningEffort.None` (отключает `<think>` у локальной qwen3:8b). `MaxOutputTokens = 2048`, чтобы блок размышлений не обрезал `tool_calls`. Промпты разделяют цитирование: `[Field/Heading]` — только факты из векторного `Context`, `[БД GeoPulse]` — результаты инструментов БД GeoPulse, `[1С]` — результаты инструментов 1C; черновики заявок всегда описываются как непроведённые. Для объектов карты промпты задают маршрутизацию: конкретный ствол (`25/11-8`, `17/4-1`, `15/9-F-12`) → `get_wellbore_info`, конкретная лицензия (`1174 S`, `PL 1174 S`, `1283`) → `get_licence_info`, результаты обеих карточек цитируются как `[БД GeoPulse]`.

**UI-действия в ответе.** `AskResponse` расширен необязательным `Actions` (`ChatAction`: `download`/`map`/`forecast`, `Label`, `Url`/`Target`). Действия собираются детерминированно из результатов инструментов (`generate_production_report` → ссылка на `/api/Reports/...`, `get_production_forecast`/`get_well_trajectory_summary` → map/forecast target), а также из action-маркеров/ссылок в тексте ответа; маркеры вырезаются из видимого текста. Фронтенд (`web/app.js`) рендерит кнопки «Скачать Excel (.xlsx)»/«Скачать CSV (.csv)», «Показать на карте» и «Открыть прогноз»; прогноз открывается как `/forecast.html?wellId=...` (поддержан `applyQueryParams` в `web/forecast.js`).

**Телеметрия инструментов.** `McpToolTelemetry` оборачивает каждый вызов: счётчик `geopulse_mcp_tool_calls_total{tool,status}` (`ok`/`error`) и гистограмма `geopulse_rag_step_duration_seconds{step="mcp_tool"}` (см. раздел 5 и `docs/lessons-learned.md`, раздел 16).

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
| `sodir-ingest` | `Ingestion.Service` (`--source sodir`, `--source reports` для `report.document`) | `SodirConsumerWorker` (группа `geopulse-sodir-consumer`), `SodirCHIngestWorker` (группа `geopulse-sodir-chingest`) | те же правила: 1 локально, 3 в проде |
| `sodir-ingest-dlq` | `SodirConsumerWorker`, `SodirCHIngestWorker` | автоматических читателей нет — разбирается вручную | те же правила автосоздания |

В каждом контуре топик данных один. Volve: все три типа событий (`well.registered`, `well.trajectory`, `production.daily`) идут в **один** топик `production-daily` — так их порядок внутри скважины гарантирован. SODIR: типы `sodir.wellbore`, `sodir.field.production.monthly`, `sodir.field.description`, `sodir.field`, `sodir.licence`, `sodir.wellbore.formation.top`, `sodir.licence.polygon`, `sodir.field.polygon` идут в `sodir-ingest`; туда же `ReportsIngestionService` публикует `report.document` (чанки текстовых отчётов Volve и `docs/*.md`). `deploy.sh` создаёт все четыре топика идемпотентно (`--if-not-exists`).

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

В контуре SODIR ключ — код сущности события (`SodirIngestionService`): `sodir.wellbore` — `npdidWellbore`, `sodir.field.production.monthly` — `npdidInformationCarrier`, `sodir.field` / `sodir.field.description` / `sodir.field.polygon` — `npdidField`, `sodir.licence` / `sodir.licence.polygon` — `npdidLicence`, `sodir.wellbore.formation.top` — `npdWellBoreCode`. События одного ствола/месторождения/лицензии попадают в одну партицию; DLQ использует ключ исходного сообщения. Для `report.document` (`ReportsIngestionService`) ключ — имя скважины/месторождения (`wellName`/`fieldName`, иначе `VOLVE`; системные документы `docs/*.md` — `GeoPulse`).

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

**Прод (`docker-compose.prod.yml`)** — 9 постоянных сервисов: `postgres`, `kafka`, `clickhouse`, `qdrant`, `embeddings`, `consumer`, `chingest`, `webapi`, `caddy`; плюс одноразовый `ingestion` в профиле `init` (образ `geopulse-ingestion`, контур выбирается аргументом `--source volve|sodir|all`). Наружу опубликованы только 80/443 у Caddy; `postgres`, `kafka`, `clickhouse`, `qdrant`, `embeddings` и `webapi` портов не публикуют. Образы приложения — `ghcr.io/${OWNER}/geopulse-*:${DOCKER_TAG}`.

`embeddings` (`ghcr.io/ggml-org/llama.cpp:server`, `mem_limit: 550m`) — self-hosted CPU-эмбеддер RAG: при первом старте скачивает `bge-m3-Q4_K_M.gguf` (~420 МиБ) в том `embeddings_data` и поднимает OpenAI-совместимый `/v1/embeddings` на 8080 (`--embeddings --pooling cls -c 1024 -b 1024 -ub 1024`); healthcheck — `/health`, `start_period: 90s`. `chingest` и `webapi` зависят от `embeddings: service_healthy` и по умолчанию ходят на `http://embeddings:8080/v1` (`AI__Embedding__Endpoint`); в локальном `docker-compose.yml` сервиса нет — там эмбеддинги обслуживает Ollama (`--profile local-ai`).

Внутренние адреса, к которым обращаются сервисы: `postgres:5432`, `kafka:29092`, `clickhouse:8123`, `qdrant:6334` (gRPC; HTTP — 6333), `embeddings:8080` (`/v1/embeddings`), `webapi:5146`.

**Наблюдаемость (профиль `observability`).** `prometheus`, `grafana` (loopback `127.0.0.1:3000`) и `node-exporter` в постоянный состав не входят: запускаются `docker compose -f docker-compose.prod.yml --profile observability up -d` (локально — `docker compose --profile observability up -d`). Prometheus скрейпит `webapi:5146/metrics`, себя (`localhost:9090`) и хост (`host.docker.internal:9100`); дашборд `GeoPulse AI / RAG / MCP` (`observability/grafana/provisioning/dashboards/geopulse-ai.json`) строится на метриках `WebAPI`. `/metrics` отдаёт prometheus-net (`UseHttpMetrics()` + `MapMetrics()`), метрики RAG/MCP из `System.Diagnostics.Metrics.Meter("GeoPulse.AI")` переводятся в точные Prometheus-имена (`geopulse_rag_request_duration_seconds`, `geopulse_rag_step_duration_seconds{step}`, `geopulse_rag_top_score`, `geopulse_rag_requests_total{mode}`, `geopulse_llm_tokens_total{type}`, `geopulse_mcp_tool_calls_total{tool,status}`) мостом `GeoPulseMeterBridge` (`src/GeoPulse.WebAPI/Observability/GeoPulseMeterBridge.cs`); встроенный MeterAdapter отключён (`SuppressDefaultMetrics(SuppressMeters = true)`), иначе имена получили бы префикс имени Meter (`geopulse_ai_*`).

**Трейсинг (OpenTelemetry, профиль `observability`).** Пакеты OTel входят в Release-сборку всех четырёх сервисов (`WebAPI`, `Consumer`, `CHIngest`, `Ingestion.Service`): `AddOpenTelemetry().WithTracing(...)` подписывается на источники `GeoPulse.WebAPI`, `GeoPulse.Kafka`, `GeoPulse.AI`, `ClickHouse.Client` и подключает `.AddAspNetCoreInstrumentation()` (только `WebAPI`, с фильтром по `/health` и `/metrics`), `.AddHttpClientInstrumentation()` и `.AddNpgsql()` (стабильные спаны PostgreSQL вместо beta-инструментации EF Core). Экспорт — только OTLP (`AddOtlpExporter`) и только если задан `OpenTelemetry:OtlpEndpoint` (в compose — `http://jaeger:4317` на сервис `jaeger`, `jaegertracing/all-in-one:1.62`, `mem_limit: 256m`, UI на loopback `127.0.0.1:16686`); без переменной трейсинг не регистрируется вовсе (нет слушателей `ActivitySource` — нулевые накладные расходы), а при остановленном Jaeger экспортёр молча теряет батчи. Сквозной трейс через Kafka обеспечивает `KafkaTelemetry` (`src/GeoPulse.Messaging/KafkaTelemetry.cs`, `ActivitySource("GeoPulse.Kafka")`): продюсер (`IngestionService`, `SodirIngestionService`, `ReportsIngestionService`, `DlqPublisher`) внедряет W3C `traceparent`/`tracestate` в `Headers`, консьюмеры (`ProductionConsumerService`, `SodirConsumerWorker`, `CHIngestService`, `SodirCHIngestWorker`) извлекают контекст и стартуют спан-потомок на каждое сообщение.

## 6. Подтверждённые факты

1. **Партиции `production-daily` и `sodir-ingest`.** В `docker-compose.yml` `KAFKA_NUM_PARTITIONS: 1`, в `docker-compose.prod.yml` — `3`; `deploy.sh` создаёт все четыре топика с `TOPIC_PARTITIONS=3` (`--partitions 3`). Эталоном для прода считается 3 партиции; локальная разработка использует 1 (это же значение по умолчанию `Kafka:TopicPartitions`, применяемое `TopicProvisioner`, если топик ещё не создан `deploy.sh`). Разница осознанная, а не ошибка.
2. **Контрольные числа пайплайна подтверждены.** После полного прогона ingestion на локальном стенде: `GET /api/Analytics/summary` → `totalOilVol = 10 037 080.61`, `totalDays = 15 634`; `GET /api/Analytics/monthly` по всем 7 скважинам — 526 агрегатов (по скважине 5351 — 104 строки). Значения совпали с прежними `gp.monthly_production` (см. `docs/decisions.md`, ADR-018).
3. **`kafka-ui` — только локально.** В прод-стек `kafka-ui` не входит намеренно; разбор DLQ на сервере выполняется вручную через `kafka-console-consumer.sh` (команда — в `docs/runbook.md`, раздел 1).
4. **Таблиц PostgreSQL — 9.** Реализовано девять таблиц: `wells`, `daily_production`, `well_locations`, `well_trajectories`, `well_trajectory_meta`, `sodir_wellbores`, `sodir_fields`, `sodir_licences`, `sodir_wellbore_formation_tops`. Ранее существовавшая `analytics.monthly_production` удалена как неиспользуемая (миграция `DropUnusedAnalyticsMonthlyProduction`). Дополнительные сущности исходного набора Volve (перфорации, керн, числовые survey-отчёты) не импортируются; повествовательные отчёты Volve индексируются только в Qdrant через `--source reports`.
5. **Ретраев и алертов DLQ нет.** Автоматического реплея/переупаковки DLQ и алертов по её размеру в коде нет; сообщения разбираются вручную (пункт 3). Реплей и алертинг зафиксированы как кандидаты на доработку в `docs/architecture-audit.md`.

## 7. Контур SODIR (справочные данные + RAG)

Параллельно контуру Volve добавлен отдельный поток открытых данных SODIR (`data/sodir/`). Он **не пересекается** с `production-daily` и прогнозами; поток показан на диаграмме раздела 1, ниже — детали, которые её не дублируют.

| Элемент | Роль |
| --- | --- |
| `GeoPulse.Ingestion.Service` (`Sodir/`) | парсит табличные CSV (`wellbore_*`, `field_production_monthly`, `field_description`, `field`, `licence`, `wellbore_formation_top`) и геометрии (`map_licences.csv`, `map_fields.csv`); координаты ED50 → WGS84; WKT → GeoJSON (`WktGeoJson`), активные лицензии по `prlStatus == ACTIVE` сливаются по `prlNpdidLicence` в `MultiPolygon`; публикует `sodir.wellbore`, `sodir.field.production.monthly`, `sodir.field.description`, `sodir.field`, `sodir.licence`, `sodir.wellbore.formation.top`, `sodir.licence.polygon`, `sodir.field.polygon` в `sodir-ingest`. Запуск: `--source sodir` (или `--source all` вместе с Volve) |
| `SodirConsumerWorker` | второй hosted service в `GeoPulse.Consumer`; upsert `sodir_wellbores` (`ON CONFLICT (npd_well_bore_code) DO UPDATE`), справочников `sodir_fields` / `sodir_licences` / `sodir_wellbore_formation_tops`, геометрий (`geometry_geojson jsonb` — при конфликте обновляется только геометрия) и устьев стволов SODIR в `well_locations` (`source_system = 'sodir'`, upsert по `(source_system, external_id)`) |
| `SodirCHIngestWorker` | второй hosted service в `GeoPulse.CHIngest`; пишет `gp.field_production_monthly` (`ReplacingMergeTree`), описания и `report.document` чанкует и индексирует в Qdrant; события геометрий `sodir.*.polygon` только подтверждает |
| `GeoPulse.AI` | общие AI-абстракции: `IChatClient`, `IEmbeddingGenerator<string, Embedding<float>>` (Microsoft.Extensions.AI, OpenAI-совместимые endpoint'ы), `Qdrant.Client` |

- **Векторное хранилище — Qdrant** (коллекция `geopulse_docs`, 1024 dims — мультиязычная `bge-m3`, payload-индекс на `content`). PointId — детерминированный UUID от `"{fldNpdidField}:{heading}:{chunkIndex}"`, читаемый `source_ref` хранится в payload для идемпотентных upsert.
- **AI-провайдеры**: локально — Ollama (`qwen3:8b`, `bge-m3`, профиль `local-ai`, ROCm); в проде — DeepSeek (`deepseek-chat`) + self-hosted OpenAI-совместимый эмбеддер `embeddings` (`llama.cpp server`, `bge-m3-Q4_K_M.gguf`, 1024 измерения; `AI:Embedding:*`, по умолчанию endpoint `http://embeddings:8080/v1`). Внешний embedding-провайдер подключается через `.env` (`AI_EMBEDDING_ENDPOINT`, `AI_EMBEDDING_MODEL`) без изменений кода. В локальном `docker-compose.yml` контейнер `ollama` запускается с `OLLAMA_CONTEXT_LENGTH: "16384"` (дефолтные 4096 токенов обрезали RAG-контекст из 5 чанков), а `webapi` получает `AI__Chat__DisableThinking: "true"` — для 1C-интента размышления `<think>` отключаются (`ReasoningEffort.None`).
- **Новые эндпоинты**: `GET /api/documents/search`, `POST /api/documents/ask` (RAG по описаниям месторождений); `GET /api/sodir/licences`, `GET /api/sodir/fields` и `GET /api/sodir/wellbores` (GeoJSON `FeatureCollection`, WGS84).
- **Advanced RAG (`AI:Rag:*`)**: перед поиском `IQueryRewriter`/`LlmQueryRewriter` условно переписывает follow-up вопрос (при `EnableQueryRewrite`, наличии истории диалога `AskRequest.History` или `Field` карты и вне 1C-интента) в один самодостаточный английский запрос, сохраняя коды скважин/лицензий; таймаут ≤ 4 с, при сбое — исходный вопрос. Далее `DocumentSearchService` при доступном `IReranker`/`OnnxCrossEncoderReranker` (INT8 `ms-marco-MiniLM-L-6-v2`, `Microsoft.ML.OnnxRuntime` + `Microsoft.ML.Tokenizers`, in-process в WebAPI) берёт из Qdrant `CandidateTopK = 15` (`MinScore = 0.25`), скорит пары (запрос, чанк) cross-encoder'ом (≤ 512 токенов, сигмоида) и оставляет `TopK`; без файлов `models/reranker/{model.onnx,vocab.txt}` или при `EnableReranker = false` — fallback на стандартный Qdrant `TopK`/`ScoreThreshold`. Метрики: спаны `rag.query_rewrite`/`rag.rerank` и `geopulse_rag_step_duration_seconds{step="query_rewrite"|"rerank"}`; `webapi.mem_limit: 384m`, в compose смонтирован `./models:/app/models:ro` (веса — `scripts/download-reranker.sh`, не в git).
- **Слои SODIR на карте**: `web/` рисует лицензии, контуры месторождений и устья стволов тремя переключаемыми слоями Leaflet (пейны `licences`/`fields`/`wellbores` ниже скважин, по умолчанию включены).

Последняя сверка с кодом: 2026-12-22
