# GeoPulse

[![CI/CD](https://github.com/azamat-davletbaev/GeoPulse/actions/workflows/pipeline.yml/badge.svg)](https://github.com/azamat-davletbaev/GeoPulse/actions/workflows/pipeline.yml)

GeoPulse — демонстрационная веб-система мониторинга добычи нефти на открытых данных месторождения **Volve** (норвежский шельф, Северное море). Данные импортируются событийным пайплайном через Apache Kafka, точечные показатели хранятся в PostgreSQL, сырые суточные события — в ClickHouse, а помесячная аналитика агрегируется на лету. Поверх этого работает REST API и статический веб-клиент: интерактивная карта скважин с траекториями стволов, графики добычи по скважине и месторождению, отчёты в Excel и CSV. Весь стек поднимается одной командой `docker compose up -d --build`, деплой на сервер — через GitHub Actions и Caddy с автоматическим TLS.

![screenshot](docs/img/screenshot.png)

## Стек

- **.NET 10** — ASP.NET Core Web API (`GeoPulse.WebAPI`) с in-process MCP-сервером (`GeoPulse.Mcp`, `/mcp`) и три консольных сервиса (`Consumer`, `CHIngest`, `Ingestion.Service`)
- **PostgreSQL 17** — справочник скважин, суточная добыча, координаты устьев, траектории, забой
- **ClickHouse 24.8** — сырые суточные события (`ReplacingMergeTree`); помесячная аналитика агрегируется на лету
- **Apache Kafka 4.0** (KRaft, один узел) — шина между импортом и двумя потребителями, DLQ для ошибок
- **EF Core 10** + `Npgsql` — модель PostgreSQL и миграции
- **ClickHouse.Client**, **Confluent.Kafka**, **ExcelDataReader**, **ClosedXML**, **Swashbuckle**, **ModelContextProtocol.AspNetCore** (MCP Streamable HTTP/SSE)
- **CatBoost** (офлайн-обучение в Python) → **ONNX** + **Microsoft.ML.OnnxRuntime** (инференс в .NET) — гибридный прогноз добычи (Арпс+ВНФ + ML)
- **Leaflet** + **ECharts** — карта и графики (локальные vendor-файлы, без CDN)
- **Qdrant** + **Microsoft.Extensions.AI** — векторный поиск и RAG по описаниям месторождений SODIR; локально Ollama (`qwen3:8b`, `bge-m3`, профиль `local-ai`, ROCm), в проде DeepSeek + self-hosted CPU-эмбеддер `embeddings` (`llama.cpp server`, `bge-m3-Q4_K_M.gguf`, 1024d, OpenAI-совместимый `/v1/embeddings`); Advanced RAG — условное переписывание follow-up запроса (LLM) и ONNX Cross-Encoder реранкер `ms-marco-MiniLM-L-6-v2` (INT8, in-process в WebAPI)
- **MCP + 1C:Enterprise** — `GeoPulse.Mcp` (14 инструментов: 12 read-only + 2 черновика заявок) и двухрежимный клиент 1C (HTTP-сервис `/hs/` или OData `GET`, allow-list, `$top ≤ 20`, таймаут 5 с) со встроенным `MockOneCClient`
- **Observability** — Prometheus + Grafana (профиль `observability`): латентность RAG, токены LLM, вызовы MCP-инструментов; распределённая трассировка OpenTelemetry (OTLP → Jaeger, `jaeger` в профиле `observability`)
- **Docker Compose**, **Caddy 2.8** (авто-HTTPS), **GitHub Actions** (CI/CD, образы в ghcr.io)

## Возможности

- **Карта скважин**: устья, линии траекторий стволов и забои; выбор скважины кликом по любому из объектов или строкой списка.
- **Панель скважины**: помесячный график добычи нефти и воды и сводка — суммарные нефть и вода, обводнённость, пик добычи, период работы, доля в добыче месторождения, глубина забоя и длина ствола.
- **Отчёты**: сводка и график по месторождению, выгрузка `monthly.xlsx` (листы «Сводка», «Помесячно», «По скважинам»), `monthly.csv` и персональный отчёт по скважине `wells/{wellId}.xlsx`.
- **Гибридный прогноз добычи (промышленный стандарт)**: кривые падения Арпса (DCA) + характеристика вытеснения по ВНФ (метод Назарова–Сипачёва) с расчётом остаточных извлекаемых запасов (ОИЗ) до экономического предела (обводнённость 98% / 5 м³/сут) и Physics-Informed CatBoost → ONNX. Расчёт в среднесуточном дебите работающей скважины (м³/сут), правило остановленного фонда (нулевой базовый прогноз без «воскрешения»), режимы «ретропрогноз» и «от конца истории» (`GET /api/forecast?mode=&cutoffDate=`). Два графика (динамика добычи и полулогарифмическая характеристика вытеснения на всей истории разработки) и карточка промысловых показателей со сравнением точности Арпс+ВНФ и CatBoost; базовые участки тренда — окно аппроксимации Арпса и участок ВНФ — выбираются интерактивными ползунками с пересчётом параметров и ОИЗ на сервере.
- **REST API**: скважины, карточка скважины, страница суточной добычи с фильтром по датам и пагинацией, траектория в WGS84, аналитика из ClickHouse, Swagger, `/health`.
- **SODIR + RAG**: загрузка открытых данных SODIR (`data/sodir/`) в отдельный контур Kafka → PostgreSQL/ClickHouse; справочник стволов, помесячная добыча по месторождениям и поиск по описаниям месторождений (`GET /api/documents/search`, `POST /api/documents/ask`).
- **MCP + 1C:Enterprise**: встроенный MCP-сервер `/mcp` (Streamable HTTP/SSE) с четырнадцатью инструментами — двенадцатью read-only (`get_wells_by_field`, `get_wellbore_info`, `get_licence_info`, `get_sodir_fields_summary`, `get_sodir_licences_summary`, `list_volve_wells`, `get_well_trajectory_summary`, `generate_production_report`, `get_production_metrics`, `get_production_forecast`, `get_1c_warehouse_stock`, `get_1c_maintenance_orders`) и двумя черновиками заявок (`create_1c_issue_request` — выдача при остатке > 0, `create_1c_purchase_request` — закупка при остатке = 0; `ReadOnly = false`, создаются только непроведённые документы: `Status = "Черновик"`, `Posted = false`, Human-in-the-Loop). Каталоговые инструменты отвечают на вопросы о месторождениях/лицензиях (`sodir_fields`/`sodir_licences`), `list_volve_wells` даёт точные коды скважин, `get_well_trajectory_summary` — максимумы MD/TVD/инклинометра и координаты устья/забоя, `generate_production_report` — готовую ссылку на `/api/Reports/...` с описанием листов. Карточки объектов карты — `get_wellbore_info` (ствол SODIR по имени `25/11-8`, `17/4-1`, `15/9-F-12` или коду НПД: месторождение, лицензия, оператор, статус, глубины MD/TVD, даты и до 15 горизонтов) и `get_licence_info` (лицензия SODIR по имени `1174 S`, `PL 1174 S`, `1283` или коду НПД: статус, даты, площади, оператор, связанные месторождения, открытия и стволы). Интеграция с 1C:Enterprise двухрежимная: собственный HTTP-сервис (`/hs/geopulse/stock`, `/hs/geopulse/orders`, включая `POST /orders` для черновика) или OData HTTP `GET` (allow-list сущностей, `$top ≤ 20`, таймаут 5 с), с разбором как `{"value":[...]}`, так и корневого массива `[...]`; если `OneC:BaseUrl` пуст — встроенный потокобезопасный `MockOneCClient` с остатками Volve (`ППД-001` 0, `ГЛК-001` 3, `УЗ-001` 2). Те же инструменты доступны AI-ассистенту через Tool Calling (`POST /api/documents/ask`, не более 3 итераций, `IncludeDetailedErrors = true`) с раздельными ссылками на источники `[БД GeoPulse]` и `[1С]`; маршрутизация по интенту (`IsOneCIntent`, `IsReportAndForecastIntent`, `IsCatalogAndMapIntent`, иначе базовый набор) передаёт 8B-модели не более 5–6 релевантных схем, инструменты остаются доступны и при пустой выдаче Qdrant (кроме чистого приветствия), а ответ может содержать структурированные `actions` для кнопок «Скачать Excel (.xlsx)», «Показать на карте» и «Открыть прогноз».
- **Наблюдаемость RAG/MCP**: Prometheus (`GET /metrics`) и Grafana (профиль `observability`, дашборд `GeoPulse AI / RAG / MCP`) — латентность RAG и его шагов, расход токенов LLM, вызовы MCP-инструментов (`geopulse_rag_*`, `geopulse_llm_tokens_total`, `geopulse_mcp_tool_calls_total`).
- **Событийный импорт**: Excel + текстовые выгрузки WITSML → Kafka → PostgreSQL/ClickHouse, идемпотентная запись, DLQ с причинами отказов.
- **Эксплуатация**: `docker compose`-стек с healthcheck'ами, деплой по SSH с health-gate и откатом по тегу образа, скрипт бэкапа PostgreSQL.

## Архитектура

```
Volve:  Excel + WITSML-текст ──▶ Ingestion.Service (--source volve) ──▶ Kafka "production-daily"
                                            ├─▶ Consumer ──▶ PostgreSQL (точечные данные)
                                            ├─▶ CHIngest ──▶ ClickHouse gp (сырые события)
                                            └─▶ "production-daily-dlq" (ошибочные события)

SODIR:  data/sodir/*.csv ──▶ Ingestion.Service (--source sodir) ──▶ Kafka "sodir-ingest"
                                            ├─▶ SodirConsumerWorker ──▶ PostgreSQL sodir_wellbores
                                            └─▶ SodirCHIngestWorker ──▶ ClickHouse gp.field_production_monthly
                                                                  └─▶ Qdrant geopulse_docs (1024d)

ClickHouse gp.production_daily (FINAL) ──▶ WebAPI (помесячная агрегация на лету)
PostgreSQL public.* ──▶ WebAPI ──▶ web/ (Leaflet + ECharts) ──▶ Caddy
Qdrant geopulse_docs ──▶ WebAPI (RAG: /api/documents/*)
CHIngest / WebAPI ──▶ embeddings (llama.cpp server, bge-m3-Q4_K_M, 1024d)
WebAPI (/mcp + Tool Calling) ──▶ GeoPulse.Mcp ──▶ PostgreSQL / ClickHouse / 1C:Enterprise (/hs/ или OData) / MockOneCClient
WebAPI /metrics ──▶ Prometheus ──▶ Grafana (RAG / LLM / MCP)
```

Подробно — сервисы, обоснование двух хранилищ, формат сообщений и партиционирование: [docs/architecture.md](docs/architecture.md).

## Быстрый старт

```bash
git clone https://github.com/azamat-davletbaev/GeoPulse.git
cd GeoPulse
docker compose up -d --build
dotnet run --project src/GeoPulse.Ingestion.Service                    # импорт Volve (по умолчанию)
dotnet run --project src/GeoPulse.Ingestion.Service -- --source sodir  # опционально: импорт SODIR (CSV → sodir-ingest)
dotnet run --project src/GeoPulse.Ingestion.Service -- --source all    # оба контура: Volve, затем SODIR
```

Локальные LLM/эмбеддинги для RAG (Ollama, ROCm) запускаются отдельным профилем:
`docker compose --profile local-ai up -d ollama` и затем `ollama pull qwen3:8b` / `ollama pull bge-m3`.
Контейнер `ollama` стартует с `OLLAMA_CONTEXT_LENGTH=16384` (дефолтные 4096 токенов обрезали 5-чанковый RAG-контекст), а локальный `docker-compose.yml` включает `AI:Chat:DisableThinking=true` — для 1C-интента размышления `<think>` отключаются (`ReasoningEffort.None`).

Приложение: <http://localhost:5146/> (Swagger — `/swagger`, Kafka UI — <http://localhost:8080>).

Пошаговая инструкция с нуля (требования, переменные `.env`, миграции, заполнение ClickHouse, тесты) — в [docs/development.md](docs/development.md).

## Документация

| Документ | О чём |
| --- | --- |
| [docs/architecture.md](docs/architecture.md) | поток данных, роли сервисов, почему PostgreSQL и ClickHouse, Kafka как шина, формат сообщений |
| [docs/architecture-audit.md](docs/architecture-audit.md) | аудит фактической архитектуры: структура solution, потоки данных, пробелы и техдолг |
| [docs/domain.md](docs/domain.md) | предметная область, схемы PostgreSQL и ClickHouse, топики, датасет Volve, формулы |
| [docs/development.md](docs/development.md) | локальный запуск с нуля, структура solution, тесты |
| [docs/runbook.md](docs/runbook.md) | эксплуатация: команды на сервере, деплой, откат, диагностика, бэкапы |
| [docs/features.md](docs/features.md) | функции веб-интерфейса, все API-эндпоинты, расчёт метрик |
| [DEPLOY.md](DEPLOY.md) | подготовка VPS и первый деплой (ручные шаги) |

## RagEval (бенчмарк RAG & MCP)

Лёгкий pure-C# бенчмарк `RagEval` (`tests/GeoPulse.Tests/RagEval/`) оценивает RAG/MCP-ассистента на 25 golden-кейсах (`Volve`, `Sodir`, `GeoPulseDbMcp`, `OneCMcp`, `Guardrail`): детерминированные Context Recall@5, Citation/Guardrail Accuracy и латентность плюс оценки LLM-судьи (Faithfulness, Answer Relevance), с отчётом в [`docs/rag-eval-report.md`](docs/rag-eval-report.md). В CI не входит (`--filter "Category!=RagEval"`) и запускается по требованию при поднятом WebAPI и доступной модели-судье (по умолчанию Ollama `qwen3:8b`):

```bash
dotnet test tests/GeoPulse.Tests --filter "Category=RagEval"
```

Адрес API, модель-судья и прочие параметры задаются переменными `RAGEVAL_BASE_URL`, `RAGEVAL_JUDGE_ENDPOINT`, `RAGEVAL_JUDGE_API_KEY`, `RAGEVAL_JUDGE_MODEL` — подробности в [docs/development.md](docs/development.md).

## Данные и лицензия

Используется открытый набор **Volve** от Equinor под **Equinor Open Data Licence** (CC BY-NC-SA 4.0), источник — <https://www.equinor.com/energy/volve-data-sharing>. В репозитории лежат только две части набора: `data/Volve_Production_data/` (суточная добыча) и `data/Volve_Well_technical_data/WellWellbore/` (траектории); текст лицензии — `data/Volve_Production_data/license.txt`. На код репозитория лицензия данных не распространяется.

## Демо

Публичный стенд: <https://geopulse-demo.duckdns.org> (домен задаётся в `.env` как `DOMAIN`).

Последняя сверка с кодом: 2026-12-17
