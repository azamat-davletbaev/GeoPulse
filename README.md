# GeoPulse

[![CI/CD](https://github.com/azamat-davletbaev/GeoPulse/actions/workflows/pipeline.yml/badge.svg)](https://github.com/azamat-davletbaev/GeoPulse/actions/workflows/pipeline.yml)

GeoPulse — демонстрационная веб-система мониторинга добычи нефти на открытых данных месторождения **Volve** (норвежский шельф, Северное море). Данные импортируются событийным пайплайном через Apache Kafka, точечные показатели хранятся в PostgreSQL, сырые суточные события — в ClickHouse, а помесячная аналитика агрегируется на лету. Поверх этого работает REST API и статический веб-клиент: интерактивная карта скважин с траекториями стволов, графики добычи по скважине и месторождению, отчёты в Excel и CSV. Весь стек поднимается одной командой `docker compose up -d --build`, деплой на сервер — через GitHub Actions и Caddy с автоматическим TLS.

![screenshot](docs/img/screenshot.png)

## Стек

- **.NET 10** — ASP.NET Core Web API (`GeoPulse.WebAPI`) и три консольных сервиса (`Consumer`, `CHIngest`, `Ingestion.Service`)
- **PostgreSQL 17** — справочник скважин, суточная добыча, координаты устьев, траектории, забой
- **ClickHouse 24.8** — сырые суточные события (`ReplacingMergeTree`); помесячная аналитика агрегируется на лету
- **Apache Kafka 4.0** (KRaft, один узел) — шина между импортом и двумя потребителями, DLQ для ошибок
- **EF Core 10** + `Npgsql` — модель PostgreSQL и миграции
- **ClickHouse.Client**, **Confluent.Kafka**, **ExcelDataReader**, **ClosedXML**, **Swashbuckle**
- **CatBoost** (офлайн-обучение в Python) → **ONNX** + **Microsoft.ML.OnnxRuntime** (инференс в .NET) — гибридный прогноз добычи (Арпс+ВНФ + ML)
- **Leaflet** + **ECharts** — карта и графики (локальные vendor-файлы, без CDN)
- **Qdrant** + **Microsoft.Extensions.AI** — векторный поиск и RAG по описаниям месторождений SODIR; локально Ollama (`qwen3:8b`, `nomic-embed-text`, профиль `local-ai`, ROCm), в проде DeepSeek + OpenAI-совместимый embedding
- **Docker Compose**, **Caddy 2.8** (авто-HTTPS), **GitHub Actions** (CI/CD, образы в ghcr.io)

## Возможности

- **Карта скважин**: устья, линии траекторий стволов и забои; выбор скважины кликом по любому из объектов или строкой списка.
- **Панель скважины**: помесячный график добычи нефти и воды и сводка — суммарные нефть и вода, обводнённость, пик добычи, период работы, доля в добыче месторождения, глубина забоя и длина ствола.
- **Отчёты**: сводка и график по месторождению, выгрузка `monthly.xlsx` (листы «Сводка», «Помесячно», «По скважинам»), `monthly.csv` и персональный отчёт по скважине `wells/{wellId}.xlsx`.
- **Гибридный прогноз добычи (промышленный стандарт)**: кривые падения Арпса (DCA) + характеристика вытеснения по ВНФ (метод Назарова–Сипачёва) с расчётом остаточных извлекаемых запасов (ОИЗ) до экономического предела (обводнённость 98% / 5 м³/сут) и Physics-Informed CatBoost → ONNX. Расчёт в среднесуточном дебите работающей скважины (м³/сут), правило остановленного фонда (нулевой базовый прогноз без «воскрешения»), режимы «ретропрогноз» и «от конца истории» (`GET /api/forecast?mode=&cutoffDate=`). Два графика (динамика добычи и полулогарифмическая характеристика вытеснения на всей истории разработки) и карточка промысловых показателей со сравнением точности Арпс+ВНФ и CatBoost; базовые участки тренда — окно аппроксимации Арпса и участок ВНФ — выбираются интерактивными ползунками с пересчётом параметров и ОИЗ на сервере.
- **REST API**: скважины, карточка скважины, страница суточной добычи с фильтром по датам и пагинацией, траектория в WGS84, аналитика из ClickHouse, Swagger, `/health`.
- **SODIR + RAG**: загрузка открытых данных SODIR (`data/sodir/`) в отдельный контур Kafka → PostgreSQL/ClickHouse; справочник стволов, помесячная добыча по месторождениям и поиск по описаниям месторождений (`GET /api/documents/search`, `POST /api/documents/ask`).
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
                                                                  └─▶ Qdrant geopulse_docs (768d)

ClickHouse gp.production_daily (FINAL) ──▶ WebAPI (помесячная агрегация на лету)
PostgreSQL public.* ──▶ WebAPI ──▶ web/ (Leaflet + ECharts) ──▶ Caddy
Qdrant geopulse_docs ──▶ WebAPI (RAG: /api/documents/*)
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
`docker compose --profile local-ai up -d ollama` и затем `ollama pull qwen3:8b` / `ollama pull nomic-embed-text`.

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

## Данные и лицензия

Используется открытый набор **Volve** от Equinor под **Equinor Open Data Licence** (CC BY-NC-SA 4.0), источник — <https://www.equinor.com/energy/volve-data-sharing>. В репозитории лежат только две части набора: `data/Volve_Production_data/` (суточная добыча) и `data/Volve_Well_technical_data/WellWellbore/` (траектории); текст лицензии — `data/Volve_Production_data/license.txt`. На код репозитория лицензия данных не распространяется.

## Демо

Публичный стенд: <https://geopulse-demo.duckdns.org> (домен задаётся в `.env` как `DOMAIN`).

Последняя сверка с кодом: 2026-12-14
