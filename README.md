# GeoPulse

[![CI/CD](https://github.com/azamat-davletbaev/GeoPulse/actions/workflows/pipeline.yml/badge.svg)](https://github.com/azamat-davletbaev/GeoPulse/actions/workflows/pipeline.yml)

GeoPulse — демонстрационная веб-система мониторинга добычи нефти на открытых данных месторождения **Volve** (норвежский шельф, Северное море). Данные импортируются событийным пайплайном через Apache Kafka, точечные показатели хранятся в PostgreSQL, сырые суточные события — в ClickHouse, а помесячная аналитика агрегируется на лету. Поверх этого работает REST API и статический веб-клиент: интерактивная карта скважин с траекториями стволов, графики добычи по скважине и месторождению, отчёты в Excel и CSV. Весь стек поднимается одной командой `docker compose up -d --build`, деплой на сервер — через GitHub Actions и Caddy с автоматическим TLS.

Помимо Volve, отдельный контур загружает открытые данные SODIR (стволы, месторождения, лицензии, помесячная добыча) в PostgreSQL, ClickHouse и Qdrant. Поверх данных работают гибридный прогноз добычи (Арпс+ВНФ + CatBoost → ONNX), AI-ассистент с RAG по описаниям месторождений и отчётам Volve (отвечает на `POST /api/documents/ask`) и встроенный MCP-сервер `/mcp`, чьи инструменты также читают 1C:Enterprise и создают там черновики заявок.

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
- **Qdrant** + **Microsoft.Extensions.AI** — векторный поиск и RAG по описаниям месторождений SODIR: локально Ollama (`qwen3:8b`, `bge-m3`, профиль `local-ai`), в проде DeepSeek + self-hosted эмбеддер `embeddings`.
  Advanced RAG (условное переписывание запроса, ONNX cross-encoder) — подробнее в [docs/architecture.md §7](docs/architecture.md).
- **MCP + 1C:Enterprise** — `GeoPulse.Mcp` (14 инструментов: 12 read-only + 2 черновика заявок) и двухрежимный клиент 1C (HTTP-сервис `/hs/` или OData `GET`, allow-list, `$top ≤ 20`, таймаут 5 с) со встроенным `MockOneCClient`
- **Observability** — Prometheus + Grafana (профиль `observability`): латентность RAG, токены LLM, вызовы MCP-инструментов; распределённая трассировка OpenTelemetry (OTLP → Jaeger, `jaeger` в профиле `observability`)
- **Docker Compose**, **Caddy 2.8** (авто-HTTPS), **GitHub Actions** (CI/CD, образы в ghcr.io)

## Возможности

- **Карта скважин**: устья, линии траекторий стволов и забои; выбор скважины кликом по любому из объектов или строкой списка.
- **Панель скважины**: помесячный график добычи нефти и воды и сводка — суммарные нефть и вода, обводнённость, пик добычи, период работы, доля в добыче месторождения, глубина забоя и длина ствола.
- **Отчёты**: сводка и график по месторождению, выгрузка `monthly.xlsx` (листы «Сводка», «Помесячно», «По скважинам»), `monthly.csv` и персональный отчёт по скважине `wells/{wellId}.xlsx`.
- **Гибридный прогноз добычи (промышленный стандарт)**: кривые падения Арпса (DCA) + характеристика вытеснения по ВНФ (метод Назарова–Сипачёва) с расчётом остаточных извлекаемых запасов (ОИЗ) до экономического предела (обводнённость 98% / 5 м³/сут) и Physics-Informed CatBoost → ONNX. Расчёт в среднесуточном дебите работающей скважины (м³/сут), правило остановленного фонда (нулевой базовый прогноз без «воскрешения»), режимы «ретропрогноз» и «от конца истории» (`GET /api/forecast?mode=&cutoffDate=`). Два графика (динамика добычи и полулогарифмическая характеристика вытеснения на всей истории разработки) и карточка промысловых показателей со сравнением точности Арпс+ВНФ и CatBoost; базовые участки тренда — окно аппроксимации Арпса и участок ВНФ — выбираются интерактивными ползунками с пересчётом параметров и ОИЗ на сервере.
- **REST API**: скважины, карточка скважины, страница суточной добычи с фильтром по датам и пагинацией, траектория в WGS84, аналитика из ClickHouse, Swagger, `/health`.
- **SODIR + RAG**: загрузка открытых данных SODIR (`data/sodir/`) в отдельный контур Kafka → PostgreSQL/ClickHouse; справочник стволов, помесячная добыча по месторождениям и поиск по описаниям месторождений и отчётам Volve (`GET /api/documents/search`, `POST /api/documents/ask`).
- **MCP + 1C:Enterprise**: встроенный MCP-сервер `/mcp` (Streamable HTTP/SSE) — 14 инструментов (12 read-only + 2 черновика заявок).
  - Черновики (`create_1c_issue_request`, `create_1c_purchase_request`) создают только непроведённые документы (`Status = "Черновик"`, `Posted = false`), проведение остаётся за человеком (Human-in-the-Loop).
  - Доступ к 1C — в двух режимах: собственный HTTP-сервис (`/hs/`) или OData `GET`; при пустом `OneC:BaseUrl` работает встроенный `MockOneCClient`.
  - Полный каталог инструментов, allow-list, `$top`, таймауты и Tool Calling ассистента — в [docs/architecture.md §2.3](docs/architecture.md).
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
                                            ├─▶ SodirConsumerWorker ──▶ PostgreSQL sodir_* + well_locations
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
`docker compose --profile local-ai up -d ollama` и затем `docker compose exec ollama ollama pull qwen3:8b` / `docker compose exec ollama ollama pull bge-m3`.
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

Последняя сверка с кодом: 2026-12-22
