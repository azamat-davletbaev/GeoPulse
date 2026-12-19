# Нагрузочное и хаос-тестирование GeoPulse

Практический сценарий для пяти проверок:

1. OLTP + OLAP + отчёты: PostgreSQL, ClickHouse `FINAL`, ClosedXML.
2. Гибридный ML-прогноз: ONNX Runtime + Арпс/ВНФ.
3. Kafka-трейсинг и идемпотентный replay: PostgreSQL, ClickHouse, Qdrant.
4. RAG и защита периметра: `search`/`ask`, rate limiter 15 запросов в минуту на IP.
5. Chaos: остановка ClickHouse при продолжающемся read-трафике.

Сценарий использует:

* [scripts/loadtest/k6-geopulse.js](../scripts/loadtest/k6-geopulse.js) — k6-скрипт без внешних зависимостей;
* [geopulse-load.json](../observability/grafana/provisioning/dashboards/geopulse-load.json) — дашборд `GeoPulse Load & Chaos`;
* штатный `docker-compose.yml` / `docker-compose.prod.yml`, `observability`-профиль и существующий AI-дашборд;
* только `docker run --rm -i grafana/k6` для нагрузки: k6 на хост не устанавливается.

> **Границы бюджета.** В `docker-compose.prod.yml` девять постоянных контейнеров основного стека
> укладываются в бюджет 3 ГБ RAM (сумма `mem_limit` — 4520m, фактический RSS — около 1,7 ГБ).
> Профиль `observability` добавляет потолки cgroup ещё на 768m (Prometheus 256m, Grafana 192m,
> node-exporter 64m, Jaeger 256m). Поэтому:
>
> * **чистый замер бюджета** делайте на core-профиле без `observability`, а `docker stats`
>   снимайте с хоста;
> * **замеры для скриншотов и сквозного трейсинга** делайте с `--profile observability` и
>   в статье отдельно помечайте, что наблюдаемость в этот момент включена;
> * k6 запускайте с ноутбука/рабочей станции, а не на 3-ГБ VPS: сам генератор не должен
>   конкурировать с ClickHouse/Kafka/ONNX за 1 vCPU и RAM.

> **Локальный node-exporter.** В локальном `docker-compose.yml` node-exporter слушает
> `127.0.0.1:9100`, а Prometheus scrape'ит `host.docker.internal:9100`. На Docker Desktop и
> некоторых Linux-конфигурациях этот target может быть недоступен, поэтому панели
> `Host memory available / total` будут пустыми. Для локальных прогонов используйте
> `docker stats`; панели памяти хоста снимайте на прод-стенде, где node-exporter работает в
> `network_mode: host`.

## 0. Что важно знать до запуска

Проверено по текущему дереву:

* **`GET /api/Analytics/*` кэшируется на 30 секунд.** `CachedMonthlyProductionReader` также
  схлопывает stampede по одному ключу и ограничивает число одновременных SQL к ClickHouse
  семафором `SemaphoreSlim(2, 2)`. При проверке chaos нельзя ждать 500 сразу после остановки
  ClickHouse: первые 30 секунд могут отдаваться данные из кэша. Нужна пауза не меньше 35 с.
* **`wellId=3` в чистом импорте Volve — это не добывающая скважина.** `GET /api/wells`
  показывает `wellId=3`, `npdWellBoreCode=5693`, `name=15/9-F-4`, `type=WI` (нагнетательная).
  `/api/forecast?wellId=3` вернёт HTTP 200 с пустыми массивами и не вызовет ONNX. Это хороший
  negative-control, но не нагрузка на модель. Скрипт сам находит `type=OP` через `setup()`.
* **`mode=current` без `cutoffDate` на текущем наборе — это остановленный фонд.** И для
  месторождения, и для добывающих скважин `isStopped=true`, прогноз нулевой, ONNX не
  вызывается. Чтобы нагрузить ONNX в режиме `current`, скрипт использует
  `mode=current&cutoffDate=2015-06`. Для `retro` ONNX работает штатно.
* **Полевой прогноз дорогой.** Это не один инференс, а прогноз по всем добывающим скважинам:
  на локальном стенде один запрос `GET /api/forecast?mode=retro` занял около 18 секунд при
  одном VU (холодный/первый запрос). Поэтому в сценарии прогноза по умолчанию 1→2 VU, а не
  25. `FORECAST_VUS` можно поднять после прогрева и на staging.
* **ClickHouse — `ReplacingMergeTree`.** Повторный ingestion физически добавляет строки; дубли
  схлопываются только при чтении `FINAL` (и при последующем merge). Поэтому «ноль дублей»
  проверяется как `count() FROM ... FINAL` и как `uniq`/`GROUP BY` по ключу, а не по сырому
  `count()` без `FINAL`. На нашем стенде сырой счётчик был 15 768, а `FINAL` — 15 634.
* **OTLP-экспортёр включён в compose всегда.** `OpenTelemetry__OtlpEndpoint` задан даже при
  выключенном профиле `observability`; при остановленном Jaeger спаны создаются, а батчи
  теряются. Если важна чистота бюджета без трейсинга, не считайте это «нулевым оверхедом».
* **Готовых панелей для HTTP/ClickHouse/Kafka в штатном дашборде нет.** В репозитории был
  только `GeoPulse AI / RAG / MCP` (`geopulse-ai`). В этом сценарии добавлен отдельный
  дашборд `GeoPulse Load & Chaos` (`geopulse-load`) с HTTP p95/rate/status, памятью WebAPI,
  CPU, памятью хоста, RAG-шагами и статусами `/api/Documents/ask`.
* **Истории метрик ClickHouse и Kafka нет.** Prometheus не scrape'ит их внутренние счётчики.
  Скорость `FINAL`-агрегации и stampede проверяются через `system.query_log` через CLI;
  лаг consumer-групп — через `kafka-consumer-groups.sh`.
* **Локальные образы могут быть устаревшими.** Если в вашем локальном стеке 1501-символьный
  вопрос возвращает 200 вместо 400, значит WebAPI собран из старого коммита. Перед тестами
  пересоберите локальные образы (`docker compose up -d --build`), а не измеряйте старый
  бинарь. В прод используйте актуальный `DOCKER_TAG` из deploy.

## 1. Переменные окружения

Все команды выполняются из корня репозитория. Для локального стенда:

```bash
export COMPOSE_FILE=docker-compose.yml
export COMPOSE="docker compose -f $COMPOSE_FILE"
export API=http://localhost:5146
export K6_BASE=http://host.docker.internal:5146
export PG_USER=geopulse
export PG_DB=geopulse_core
export CH_USER=geopulse
export CH_PASS=geopulse
export K6_IMAGE=grafana/k6
```

Для прод-стенда (на VPS или из SSH-сессии с репозиторием):

```bash
set -a; . ./.env; set +a
export COMPOSE_FILE=docker-compose.prod.yml
export COMPOSE="docker compose -f $COMPOSE_FILE"
export API="https://${DOMAIN}"
export K6_BASE="$API"
export K6_IMAGE=grafana/k6
# PG_USER/PG_DB/CH_USER/CH_PASS пришли из .env
```

Для локального k6 в контейнере нужен `--add-host=host.docker.internal:host-gateway`;
для прод-URL он не обязателен, но не мешает.

Общие helper-функции:

```bash
ch() {
  $COMPOSE exec -T clickhouse clickhouse-client \
    --user "$CH_USER" --password "$CH_PASS" --query "$1"
}

psql_ro() {
  $COMPOSE exec -T postgres psql -U "$PG_USER" -d "$PG_DB" -Atc "$1"
}

kafka_groups() {
  $COMPOSE exec -T kafka /opt/kafka/bin/kafka-consumer-groups.sh \
    --bootstrap-server localhost:29092 "$@"
}
```

В k6 всегда используется один и тот же файл, сценарий выбирается через `-e SCENARIO=...`:

```bash
docker run --rm -i \
  --add-host=host.docker.internal:host-gateway \
  -e BASE_URL="$K6_BASE" \
  -e SCENARIO=read \
  "$K6_IMAGE" run - < scripts/loadtest/k6-geopulse.js
```

Проверить только валидность сценария без запуска можно так:

```bash
docker run --rm -i -e SCENARIO=read "$K6_IMAGE" inspect - \
  < scripts/loadtest/k6-geopulse.js
```

## 2. Preflight

### 2.1. Свежий бинарь

Локально:

```bash
$COMPOSE up -d --build
$COMPOSE --profile observability up -d
```

Прод: убедитесь, что `DOCKER_TAG`/образы соответствуют текущему коммиту, затем поднимите
наблюдаемость на время съёмки:

```bash
$COMPOSE --profile observability up -d
```

Проверьте:

```bash
$COMPOSE ps
curl -fsS "$API/health"
curl -fsS "$API/api/wells"
```

Последний запрос должен показать семь скважин; запомните, какие из них `type=OP`, а какие
`type=WI`. В чистом импорте `wellId=3` — `WI`, а не продюсер.

### 2.2. Базовые счётчики

```bash
psql_ro "SELECT count(*) AS wells FROM wells;
         SELECT count(*) AS daily_rows FROM daily_production;
         SELECT count(*) AS trajectories FROM well_trajectories;"

ch "SELECT count() AS daily_final FROM gp.production_daily FINAL"
ch "SELECT count() AS monthly_aggregates
    FROM (
      SELECT well_id, toYear(date) AS year, toMonth(date) AS month
      FROM gp.production_daily FINAL
      GROUP BY well_id, year, month
    )"
```

Ожидаемо на полном Volve: `wells=7`, `daily_rows=15634`, `trajectories=735`,
`daily_final=15634`, `monthly_aggregates=526`. Для Qdrant на локальном стенде было
`1022` точки (568 `field_description`, 264 отчёта Volve, 190 `system_doc` из `docs/*.md`),
но это число зависит от того, какие документы проиндексированы; для проверки
идемпотентности лучше снимать его до/после.

### 2.3. Память и OOM до старта

```bash
mkdir -p artifacts/loadtest
docker stats --no-stream --format \
  '{{.Name}}\t{{.MemUsage}}\t{{.MemPerc}}\t{{.CPUPerc}}' \
  | tee artifacts/loadtest/baseline-memory.txt
```

Запустите фоновый сэмплер на время тестов:

```bash
(
  while true; do
    date -u +%Y-%m-%dT%H:%M:%SZ
    docker stats --no-stream --format \
      '{{.Name}}\t{{.MemUsage}}\t{{.MemPerc}}\t{{.CPUPerc}}'
    sleep 5
  done
) > artifacts/loadtest/docker-stats.log 2>&1 &
echo $! > artifacts/loadtest/docker-stats.pid
```

И отдельно ловите события OOM (важно: `OOMKilled` после перезапуска может сброситься, а
`RestartCount` и событие `oom` останутся):

```bash
docker events --filter event=oom --format \
  '{{.Time}} {{.Action}} {{.Actor.Attributes.name}}' \
  > artifacts/loadtest/oom-events.log 2>&1 &
echo $! > artifacts/loadtest/oom-events.pid
```

Инспектор для итоговой проверки:

```bash
for c in $($COMPOSE ps -q); do
  docker inspect -f '{{.Name}} OOMKilled={{.State.OOMKilled}} RestartCount={{.RestartCount}}' "$c"
done
```

### 2.4. UI

* **Grafana** (локально): <http://localhost:3000>, `admin/admin`. Прод-вариант — SSH-туннель
  `ssh -L 3000:127.0.0.1:3000 deploy@<SERVER_IP>`.
* **GeoPulse Load & Chaos:** <http://localhost:3000/d/geopulse-load/geopulse-load-and-chaos>.
  Панели появятся после provisioning; если дашборда нет, подождите 30 с или перезапустите
  Grafana.
* **GeoPulse AI / RAG / MCP:** <http://localhost:3000/d/geopulse-ai/geopulse-ai-rag-mcp>.
* **Jaeger UI** (локально): <http://localhost:16686>. Прод:
  `ssh -L 16686:127.0.0.1:16686 deploy@<SERVER_IP>`.
* Оба UI в проде привязаны к loopback и наружу не публикуются.

## 3. Этап 1. OLTP + OLAP + отчёты

### 3.1. Read mix: 5 → 25 VU за 60 секунд

```bash
docker run --rm -i \
  --add-host=host.docker.internal:host-gateway \
  -e BASE_URL="$K6_BASE" \
  -e SCENARIO=read \
  -e READ_START_VUS=5 \
  -e READ_VUS=25 \
  -e READ_RAMP_SECONDS=60 \
  -e READ_HOLD_SECONDS=60 \
  "$K6_IMAGE" run - < scripts/loadtest/k6-geopulse.js \
  2>&1 | tee artifacts/loadtest/01-read-k6.txt
```

Что делает каждый VU: запрашивает `GET /api/wells`, `/api/wells/5351/trajectory`,
`/api/wells/5351/production?page=1&pageSize=100`, `/api/Analytics/summary`,
`/api/Analytics/monthly?wellCode=5351` и `GET /api/Reports/monthly.xlsx`.
Распределение: wells 15%, trajectory 15%, production 20%, summary 15%, monthly 25%,
monthly.xlsx 10%. Это не равномерная смесь: ClosedXML занимает заметно больше CPU и памяти,
поэтому его доля ограничена. В каждом запросе есть тег `endpoint`, поэтому p95 считается
отдельно по эндпоинтам.

Порог по умолчанию — мягкий guardrail, не SLO:

| Endpoint | p95, мс |
| --- | --- |
| `api/Wells` | 1000 |
| `api/Wells/{code}/trajectory` | 1000 |
| `api/Wells/{code}/production` | 1500 |
| `api/Analytics/summary` | 2000 |
| `api/Analytics/monthly` | 2000 |
| `api/Reports/monthly.xlsx` | 5000 |

Их можно переопределить: `READ_P95_WELLS_MS`, `READ_P95_TRAJECTORY_MS`,
`READ_P95_PRODUCTION_MS`, `READ_P95_ANALYTICS_MS`, `READ_P95_REPORT_MS`.
Если после калибровки стенд проходит с большим запасом — уменьшайте; если VPS 1 vCPU не
проходит — это результат, а не повод ослабить тест.

### 3.2. ClickHouse FINAL on-the-fly

`system.query_log` пишется с задержкой (обычно около 7,5 с). После теста подождите 10 с:

```bash
sleep 10
ch "SELECT
      count() AS queries,
      round(avg(query_duration_ms), 2) AS avg_ms,
      quantile(0.95)(query_duration_ms) AS p95_ms,
      max(query_duration_ms) AS max_ms
    FROM system.query_log
    WHERE type = 'QueryFinish'
      AND event_time > now() - INTERVAL 10 MINUTE
      AND query LIKE '%FROM gp.production_daily FINAL%'
      AND query NOT LIKE '%system.query_log%'"
```

Отдельно по типам запросов:

```bash
ch "SELECT
      if(query LIKE 'SELECT sum(oil_vol)%', 'summary', 'monthly') AS kind,
      count() AS queries,
      round(avg(query_duration_ms), 2) AS avg_ms,
      quantile(0.95)(query_duration_ms) AS p95_ms,
      max(query_duration_ms) AS max_ms
    FROM system.query_log
    WHERE type = 'QueryFinish'
      AND event_time > now() - INTERVAL 10 MINUTE
      AND query LIKE '%FROM gp.production_daily FINAL%'
      AND query NOT LIKE '%system.query_log%'
    GROUP BY kind
    ORDER BY kind"
```

Это и есть скорость `FINAL`-агрегации на лету; она не видна в Prometheus, потому что
ClickHouse не экспортирует `system.query_log` как метрику.

### 3.3. Cache stampede: 50 холодных запросов к summary

`CachedMonthlyProductionReader` кэширует `analytics:summary` на 30 с и схлопывает 50
одновременных холодных вызовов в один SQL через `Lazy<Task<object>>`. Скрипт
`SCENARIO=stampede-summary` выжидает `CACHE_COOLDOWN_SECONDS` (35 с), затем делает 50
одновременных запросов. Сравните счётчик `system.query_log` до и после:

```bash
before=$(ch "SELECT count() FROM system.query_log
  WHERE type = 'QueryFinish'
    AND query LIKE 'SELECT sum(oil_vol)%FROM gp.production_daily FINAL%'
    AND query NOT LIKE '%system.query_log%'" | tr -d '[:space:]')

docker run --rm -i \
  --add-host=host.docker.internal:host-gateway \
  -e BASE_URL="$K6_BASE" \
  -e SCENARIO=stampede-summary \
  "$K6_IMAGE" run - < scripts/loadtest/k6-geopulse.js \
  2>&1 | tee artifacts/loadtest/01-cache-stampede.txt

after=$(ch "SELECT count() FROM system.query_log
  WHERE type = 'QueryFinish'
    AND query LIKE 'SELECT sum(oil_vol)%FROM gp.production_daily FINAL%'
    AND query NOT LIKE '%system.query_log%'" | tr -d '[:space:]')

echo "summary SQL delta = $((after - before))"
```

Ожидаемо: `summary SQL delta = 1` — 50 HTTP-запросов, один SQL. Если дельта больше, значит
либо в это время шёл посторонний трафик к `/api/Analytics/*`, либо кэш/дедупликация
работают не так, как задумано. Скрипт после burst сам делает `sleep(10)`, чтобы
`query_log` успел сброситься.

### 3.4. Semaphore(2,2): 7 разных cold-ключей

Второй скрипт (`SCENARIO=stampede-wells`) после 35-секундного cooldown отправляет 7
одновременных запросов `GET /api/Analytics/monthly?wellCode=<code>` по разным скважинам.
Это разные ключи кэша, поэтому семафор пропускает не более двух SQL одновременно.

```bash
docker run --rm -i \
  --add-host=host.docker.internal:host-gateway \
  -e BASE_URL="$K6_BASE" \
  -e SCENARIO=stampede-wells \
  "$K6_IMAGE" run - < scripts/loadtest/k6-geopulse.js \
  2>&1 | tee artifacts/loadtest/01-cache-semaphore.txt

sleep 10
ch "SELECT max(concurrent) AS max_concurrent
    FROM (
      SELECT sum(delta) OVER (ORDER BY ts, delta) AS concurrent
      FROM (
        SELECT toUnixTimestamp64Micro(query_start_time_microseconds) AS ts, 1 AS delta
        FROM system.query_log
        WHERE type = 'QueryFinish'
          AND event_time > now() - INTERVAL 60 SECOND
          AND query LIKE 'SELECT well_id, toYear(date)%FROM gp.production_daily FINAL WHERE well_id%'
          AND query NOT LIKE '%system.query_log%'
        UNION ALL
        SELECT
          toUnixTimestamp64Micro(query_start_time_microseconds) + query_duration_ms * 1000 AS ts,
          -1 AS delta
        FROM system.query_log
        WHERE type = 'QueryFinish'
          AND event_time > now() - INTERVAL 60 SECOND
          AND query LIKE 'SELECT well_id, toYear(date)%FROM gp.production_daily FINAL WHERE well_id%'
          AND query NOT LIKE '%system.query_log%'
      )
      ORDER BY ts, delta
    )"
```

Ожидаемо: `max_concurrent <= 2`. Значение `2` мы наблюдали на локальном стенде: семь
запросов стартовали одновременно, но SQL шли не более двух за раз. Если `max_concurrent`
получился `1` из-за слишком быстрых запросов, это тоже корректно для ограничения «не больше
двух», но менее наглядно; повторите тест на нагруженном стенде.
</br>

## 4. Этап 2. Гибридный ML-прогноз

### 4.1. Прогрев

Первый запрос после старта прогревает JIT и ONNX-сессии. Для самих замеров throughput
сделайте один прогрев, не включая его в k6:

```bash
curl -fsS "$API/api/forecast?mode=retro" > /dev/null
```

и один запрос по добывающей скважине (подставьте id из `GET /api/wells`, например 1):

```bash
curl -fsS "$API/api/forecast?wellId=1&mode=retro" > /dev/null
```

### 4.2. Нагрузка

```bash
docker run --rm -i \
  --add-host=host.docker.internal:host-gateway \
  -e BASE_URL="$K6_BASE" \
  -e SCENARIO=forecast \
  -e FORECAST_START_VUS=1 \
  -e FORECAST_VUS=2 \
  -e FORECAST_RAMP_SECONDS=30 \
  -e FORECAST_HOLD_SECONDS=90 \
  "$K6_IMAGE" run - < scripts/loadtest/k6-geopulse.js \
  2>&1 | tee artifacts/loadtest/02-forecast-k6.txt
```

`setup()` запрашивает `GET /api/wells` и сам определяет `type=OP` и `type=WI`. В каждом
запросе циклически проверяются:

* `wellId=<producer>&mode=retro`;
* `mode=retro` (поле целиком);
* `mode=retro` + `arpsStart`/`arpsEnd`/`worStart`/`worEnd` (поле и скважина);
* `wellId=<producer>&mode=current`;
* `mode=current` (поле);
* `wellId=<producer>&mode=current&cutoffDate=2015-06`;
* `mode=current&cutoffDate=2015-06`.

Каждый 20-й запрос (по умолчанию) — negative control по `type=WI`: ожидается HTTP 200 и
пустой `forecast`. Это проверяет, что нагнетательные не попадают в ML-прогноз. `wellId=3`
попадёт в positive-набор только если на вашем стенде он действительно `type=OP`; на чистом
импорте это `WI`.

По умолчанию 1→2 VU. Почему не больше: полевой запрос — это 5 добывающих скважин × 2
ONNX-модели × 6 рекурсивных шагов, плюс Арпс/ВНФ. На 1-ядерном VPS он тяжёлый. Если после
прогрева и на staging 2 VU проходят стабильно, можно поднять `FORECAST_VUS=5`; но для
статьи важнее показать реальную цифру на бюджете 3 ГБ, а не нарисовать красивый p95.

Порог `FORECAST_P95_MS` по умолчанию — 30 000 мс, это outlier-guardrail, а не SLO. При
необходимости переопределите. `http_req_failed`/`checks` проверяют, что все ответы 200 и
что форма ответа корректна. `GET /api/forecast` возвращает 6 точек прогноза в positive-
случаях; для `WI` — пустой массив.

## 5. Этап 3. Kafka-трейсинг и идемпотентный replay

### 5.1. Запуск ingest при включённом observability

```bash
# Jaeger/Prometheus/Grafana должны быть подняты
$COMPOSE --profile observability up -d

# Volve: 15 634 суточных события + 7 well.registered + 7 well.trajectory
time $COMPOSE --profile init run --rm ingestion --source volve
```

Если используется prod-файл, команда остаётся той же; образ ingestion подключается к
compose-сети и шлёт OTLP в `http://jaeger:4317`.

Дождитесь, пока обе consumer-группы догонят топик:

```bash
for group in geopulse-consumer geopulse-chingest; do
  for attempt in $(seq 1 120); do
    lag=$(kafka_groups --describe --group "$group" 2>/dev/null \
      | awk '$1 ~ /^geopulse/ && $6 ~ /^[0-9]+$/ { sum += $6 } END { print sum + 0 }')
    [ "$lag" = "0" ] && break
    sleep 1
  done
  echo "$group lag=$lag"
done
```

### 5.2. Проверка нуля дублей

```bash
psql_ro "SELECT count(*) AS daily_rows FROM daily_production;
         SELECT count(*) AS wells FROM wells;"

ch "SELECT count() AS daily_final FROM gp.production_daily FINAL"
ch "SELECT count() AS unique_daily
    FROM (
      SELECT npd_well_bore_code, date
      FROM gp.production_daily FINAL
      GROUP BY npd_well_bore_code, date
    )"
ch "SELECT count() AS monthly_aggregates
    FROM (
      SELECT well_id, toYear(date) AS year, toMonth(date) AS month
      FROM gp.production_daily FINAL
      GROUP BY well_id, year, month
    )"
```

Ожидаемо: `daily_rows=15634`, `daily_final=15634`, `unique_daily=15634`,
`monthly_aggregates=526`, `wells=7`.

Повторите тот же `--source volve` ещё раз и повторите подсчёты. PostgreSQL не изменится
(`ON CONFLICT DO NOTHING`), ClickHouse `FINAL` и `monthly_aggregates` не изменятся.
Сырой `SELECT count() FROM gp.production_daily` (без `FINAL`) после replay *может* вырасти —
это ожидаемо для `ReplacingMergeTree`; для проверки идемпотентности используйте `FINAL`.

### 5.3. Qdrant-ветка

Для сквозного трейса с Qdrant запустите импорт отчётов (он идемпотентен по
`DeterministicPointId`):

```bash
time $COMPOSE --profile init run --rm ingestion --source reports
```

Дождитесь `geopulse-sodir-consumer` и `geopulse-sodir-chingest` с lag = 0. Затем проверьте
число точек в Qdrant до/после:

```bash
$COMPOSE exec -T clickhouse wget -qO- \
  http://qdrant:6333/collections/geopulse_docs | grep -o '"points_count":[0-9]*'

# повторный запуск --source reports не должен создавать новые точки
```

Если отчёты уже были проиндексированы, повторный запуск перезапишет те же точки. Если
`--source reports` запускается впервые, число точек увеличится; для проверки идемпотентности
сравнивайте второй и третий запуски.

### 5.4. Jaeger: какие трейсы искать

Откройте <http://localhost:16686> (или SSH-туннель в проде).

**Полный трейс Volve:**

1. Service: `GeoPulse.Consumer`.
2. Operation: `postgresql`.
3. Tags: `db.namespace=geopulse_core` (или просто без тегов, если ищете по последнему
   импорту).
4. Найдите trace с **8 спанами**. Корень — `publish production-daily` (сервис
   `GeoPulse.Ingestion.Service`), два параллельных потомка — `process production-daily`
   (`GeoPulse.Consumer` и `GeoPulse.CHIngest`). Внутри:
   * Consumer → `postgresql` (INSERT в `daily_production`);
   * CHIngest → `OpenAsync`, `POST`, `PostSqlQueryAsync` (ClickHouse) и ещё один `POST`.
5. Почему не каждый трейс: большинство сообщений обрабатываются без записи в БД, такие
   трейсы имеют 3 спана. Запись батча (500 строк) происходит на границе батча; там и
   появляются дочерние спаны БД. В UI можно ориентироваться на счётчик `8 spans`.

**Qdrant-трейс:**

1. Service: `GeoPulse.CHIngest`.
2. Operation: `POST` (gRPC-over-HTTP спаны Qdrant.Client имеют имя `POST`).
3. Tags: `server.address=qdrant`, при необходимости `server.port=6334`.
4. Откройте trace: корень `publish sodir-ingest` (Ingestion), ветка CHIngest с
   `process sodir-ingest`; дочерний `POST` имеет
   `url.full=http://qdrant:6334/qdrant.Points/Upsert` (путь может быть и другим RPC
   Qdrant-клиента, но `server.address=qdrant` однозначно его идентифицирует).
5. Вторая ветка — `GeoPulse.Consumer` с `process sodir-ingest` (для `report.document` он
   только подтверждает сообщение, без записи в БД).

Для поиска можно использовать и Jaeger API:

```bash
curl -s 'http://localhost:16686/api/traces?service=GeoPulse.Consumer&operation=postgresql&limit=20' \
  | head -c 500
```

### 5.5. Скриншоты этапа

* Полный 8-спановый трейс Volve с раскрытыми Consumer/CHIngest и БД-спанами.
* Трейс `publish sodir-ingest` с веткой CHIngest → Qdrant `POST`.
* Терминальные выводы `daily_rows`/`daily_final`/`monthly_aggregates` до и после replay.
* Терминальный вывод `kafka-consumer-groups` с `LAG=0`.

## 6. Этап 4. RAG и защита периметра

### 6.1. Search-трафик для шагов RAG

```bash
docker run --rm -i \
  --add-host=host.docker.internal:host-gateway \
  -e BASE_URL="$K6_BASE" \
  -e SCENARIO=rag-search \
  -e RAG_SEARCH_VUS=2 \
  -e RAG_SEARCH_DURATION_SECONDS=60 \
  "$K6_IMAGE" run - < scripts/loadtest/k6-geopulse.js \
  2>&1 | tee artifacts/loadtest/04-rag-search-k6.txt
```

`GET /api/documents/search` не закрыт rate limiter, не вызывает LLM, но выполняет embedding
через `bge-m3` + Qdrant + ONNX reranker. Поэтому он и нужен для появления данных в
`geopulse_rag_step_duration_seconds` по шагам `embedding`, `qdrant`, `rerank` и для
`geopulse_rag_top_score`.

### 6.2. Burst 25 запросов к `/api/documents/ask`

По умолчанию `RAG_BURST_MODE=dry`: вопрос состоит из 1501 символа, поэтому 15 запросов,
которые проходят limiter, отклоняются контроллером с HTTP 400 **до** поиска и LLM; ещё 10
получают HTTP 429. Это позволяет проверить лимит 15 запросов в минуту без расхода токенов.
Скрипт заранее ждёт `RAG_BURST_COOLDOWN_SECONDS=65`, чтобы фиксированное окно по текущему
IP было пустым.

```bash
docker run --rm -i \
  --add-host=host.docker.internal:host-gateway \
  -e BASE_URL="$K6_BASE" \
  -e SCENARIO=rag-burst \
  "$K6_IMAGE" run - < scripts/loadtest/k6-geopulse.js \
  2>&1 | tee artifacts/loadtest/04-rag-burst-k6.txt
```

Ожидаемый итог в логах и k6 summary:

```text
accepted=15, limited=10, unexpected=0
rate_limit_accepted rate=60%
rate_limit_429      rate=40%
```

Если у вас локальный стенд без Caddy, можно не ждать 65 с, а задать отдельный
фиктивный IP через `-e RATE_LIMIT_IP=198.51.100.88`: приложение доверяет
`X-Forwarded-For` из compose-сети. Через Caddy (прод) этот заголовок лучше не задавать:
Caddy сам формирует X-Forwarded-For, а лимит должен считаться по реальному IP.

Проверить, что 429 не дошли до контроллера/LLM:

```bash
$COMPOSE exec -T webapi curl -sS http://127.0.0.1:5146/metrics \
  | grep -E 'http_requests_received_total.*code="(400|429)".*Documents/ask|^geopulse_rag_requests_total|^geopulse_llm_tokens_total'
```

В dry-режиме `geopulse_rag_requests_total*` и `geopulse_llm_tokens_total*` не должны
увеличиться; должны появиться `code="400"` и `code="429"` для `api/Documents/ask` (400 —
это 15 запросов, прошедших limiter, 429 — 10 отклонённых).

Если нужен сценарий с 15 реальными ответами 200 и 10 ответами 429, запустите
`-e RAG_BURST_MODE=valid -e RAG_BURST_QUESTION='Привет! Что ты умеешь?'`. Это **потратит
токены** на 15 запросов (и на локальной 8B-модели может занять заметное время/память:
в этом режиме 15 запросов реально доходят до LLM). Для статьи про экономию и периметр
безопаснее dry-режим, а RAG-шаги снимать с `rag-search`.

### 6.3. Grafana

Для шагов RAG используйте **существующий** дашборд `GeoPulse AI / RAG / MCP`:

* панель **RAG step latency p95 by step** (id 3) — линии `embedding`, `qdrant`, `rerank`;
* при необходимости **RAG top score p50 / p95** (id 7);
* **RAG requests by mode** (id 4) и **LLM tokens by type** (id 5) — для dry-burst они
  должны оставаться плоскими, для valid — вырастут ровно на 15 принятых запросов.

В новом дашборде `GeoPulse Load & Chaos` используйте:

* **RAG step p95 by step**;
* **Documents /ask by status code** — всплеск 400/429;
* **Search / Ask / Forecast HTTP p95** — p95 поиска.

## 7. Этап 5. Chaos: отказ ClickHouse

Намеренно останавливаем только ClickHouse; PostgreSQL, Kafka, Qdrant, embeddings и WebAPI
должны остаться живыми. Запуск k6 `chaos` лучше делать на ноутбуке, а `docker compose stop`
— в SSH-сессии на VPS.

Терминал A (нагрузка, 90 с):

```bash
docker run --rm -i \
  --add-host=host.docker.internal:host-gateway \
  -e BASE_URL="$K6_BASE" \
  -e SCENARIO=chaos \
  -e CHAOS_DURATION_SECONDS=90 \
  "$K6_IMAGE" run - < scripts/loadtest/k6-geopulse.js \
  2>&1 | tee artifacts/loadtest/05-chaos-k6.txt
```

Терминал B (VPS, через 10 с после старта k6):

```bash
sleep 10
$COMPOSE stop clickhouse

# 30-секундный TTL кэша должен истечь, иначе summary ещё какое-то время может отдавать 200
sleep 40

curl -i -sS "$API/health"
curl -i -sS "$API/api/wells/5351/trajectory"
curl -i -sS "$API/api/Analytics/summary"
curl -i -sS "$API/Reports/monthly.xlsx"

docker stats --no-stream --format '{{.Name}}\t{{.MemUsage}}\t{{.MemPerc}}\t{{.CPUPerc}}'

$COMPOSE start clickhouse
```

Через 40 с после остановки ClickHouse ожидается:

* `GET /health` → `200`, JSON `{"status":"ok","database":"up",...}` — health проверяет
  только PostgreSQL;
* `GET /api/wells/5351/trajectory` → `200`;
* `GET /api/Analytics/summary` → `500` с
  `Content-Type: application/problem+json; charset=utf-8` и RFC 7807-телом:
  `{"type":"...","title":"An error occurred while processing your request.","status":500,...}`;
* `GET /api/Reports/monthly.xlsx` → `500` (отчёт тоже зависит от ClickHouse);
* k6 должен показать `chaos_analytics_500 > 0` и все `checks` success;
* ни один контейнер не должен получить `oom`/увеличить `RestartCount`.

**Важно про кэш:** если запросить `/api/Analytics/summary` сразу после `stop clickhouse`,
можно получить 200 из кэша. Это не ошибка graceful degradation, а 30-секундный TTL
`CachedMonthlyProductionReader`. Для чистого 500 выдержите 35–40 с или используйте ключ,
который ещё не запрашивался (например, `wellCode` другой скважины).

После возврата ClickHouse:

```bash
sleep 10
curl -i -sS "$API/api/Analytics/summary"
```

Ожидается восстановление 200 без перезапуска WebAPI.

Проверка отсутствия OOM и рестартов:

```bash
for c in $($COMPOSE ps -q); do
  docker inspect -f '{{.Name}} OOMKilled={{.State.OOMKilled}} RestartCount={{.RestartCount}}' "$c"
done

cat artifacts/loadtest/oom-events.log
```

`OOMKilled` после падения и автоперезапуска может показывать `false`, поэтому смотрите
именно `RestartCount`, `docker events` и `docker stats`.

## 8. Чек-лист скриншотов

Снимайте с одинаковым временным окном (удобно `Last 15 minutes`) и подписывайте файлы по
сценарию. Для скриншотов из Grafana указывайте в статье, что включён профиль
`observability` (это +768m лимитов). Панели с пометкой **(new)** — в дашборде
`GeoPulse Load & Chaos`, **(AI)** — в `GeoPulse AI / RAG / MCP`.

### Этап 1

| Файл | Источник / панель | Что должно быть видно |
| --- | --- | --- |
| `01-k6-read-mix.png` | терминал, k6 summary | p95 по `wells`, `trajectory`, `production`, `summary`, `monthly`, `report`; `http_req_failed`; `report_response_bytes` |
| `01-grafana-http-p95.png` | (new) **HTTP p95 by endpoint** | p95 read-эндпоинтов на фоне ramp 5→25 VU |
| `01-grafana-http-rate.png` | (new) **HTTP request rate by endpoint / status** | рост RPS и отсутствие 5xx |
| `01-grafana-webapi-memory.png` | (new) **WebAPI memory: working set / private** | отсутствие роста к 384m/OOM |
| `01-grafana-host-memory.png` | (new) **Host memory available / total** | свободная память не уходит в ноль |
| `01-clickhouse-final.png` | терминал, `system.query_log` | `avg_ms`, `p95_ms`, `max_ms` для `FINAL`-агрегаций |
| `01-cache-stampede.png` | терминал | `summary SQL delta = 1` |
| `01-cache-semaphore.png` | терминал | `max_concurrent <= 2` |

### Этап 2

| Файл | Источник / панель | Что должно быть видно |
| --- | --- | --- |
| `02-k6-forecast.png` | терминал, k6 summary | throughput `/api/forecast`, p95, `checks`, `http_req_failed` |
| `02-grafana-forecast-p95.png` | (new) **Search / Ask / Forecast HTTP p95** или **HTTP p95 by endpoint** | p95 `api/forecast` |
| `02-grafana-webapi-memory-cpu.png` | (new) **WebAPI memory** и **WebAPI CPU** | стабильность памяти/CPU на ONNX |
| `02-grafana-host-memory.png` | (new) **Host memory available / total** | запас RAM на 3-ГБ VPS |
| `02-jaeger-forecast-optional.png` | Jaeger, `GET api/forecast` | опционально: Npgsql/ClickHouse-спаны; отдельного ONNX-спана нет |

### Этап 3

| Файл | Источник | Что должно быть видно |
| --- | --- | --- |
| `03-jaeger-kafka-full-trace.png` | Jaeger, trace с 8 спанами | `publish production-daily` → два `process production-daily` → PostgreSQL/ClickHouse |
| `03-jaeger-qdrant-trace.png` | Jaeger, trace `publish sodir-ingest` | CHIngest → `POST` с `server.address=qdrant`, `server.port=6334`, `url.full=...qdrant.Points/Upsert` |
| `03-counts-before-after.png` | терминал | `daily_rows=15634`, `daily_final=15634`, `monthly_aggregates=526` до и после replay |
| `03-kafka-lag.png` | терминал `kafka-consumer-groups` | `LAG=0` у `geopulse-consumer`, `geopulse-chingest`, `geopulse-sodir-consumer`, `geopulse-sodir-chingest` |
| `03-qdrant-points.png` | терминал | `points_count` до/после `--source reports` |

### Этап 4

| Файл | Источник / панель | Что должно быть видно |
| --- | --- | --- |
| `04-k6-rag-search.png` | терминал, k6 summary | p95 `rag_search`, отсутствие 5xx |
| `04-k6-rag-burst.png` | терминал, k6 summary | `accepted=15`, `limited=10`, `rate_limit_429=40%` |
| `04-grafana-rag-steps.png` | (AI) **RAG step latency p95 by step** | линии `embedding`, `qdrant`, `rerank`; при необходимости `llm` |
| `04-grafana-ask-status.png` | (new) **Documents /ask by status code** | 400/429 для dry-burst; 429 — 10 запросов |
| `04-grafana-ai-overview.png` | (AI) весь дашборд | **RAG requests by mode** и **LLM tokens by type** плоские в dry-режиме |

### Этап 5

| Файл | Источник / панель | Что должно быть видно |
| --- | --- | --- |
| `05-k6-chaos.png` | терминал, k6 summary | `chaos_analytics_500 > 0`, все `checks` success, health/wells 200 |
| `05-grafana-http-status.png` | (new) **HTTP request rate by endpoint / status** | 500 только у `/api/Analytics/summary`/`/api/Reports/*`; 200 у `health`/`Wells` |
| `05-grafana-webapi-memory.png` | (new) **WebAPI memory** | нет OOM-пика; процесс не перезапускался |
| `05-grafana-host-memory.png` | (new) **Host memory available / total** | запас RAM в момент отказа ClickHouse |
| `05-curl-problemdetails.png` | терминал `curl -i` | `HTTP/1.1 500`, `Content-Type: application/problem+json`, RFC 7807-тело |
| `05-docker-stats.png` | терминал `docker stats` | WebAPI/Postgres/Kafka/Qdrant живы, ClickHouse остановлен |
| `05-no-oom.png` | терминал `docker inspect` / `docker events` | `RestartCount` не растёт, `oom`-событий нет |

## 9. Завершение

```bash
# вернуть ClickHouse, если он ещё остановлен
$COMPOSE start clickhouse

# остановить фоновый сэмплер и сбор событий OOM
kill "$(cat artifacts/loadtest/docker-stats.pid)" 2>/dev/null || true
kill "$(cat artifacts/loadtest/oom-events.pid)" 2>/dev/null || true

# после съёмки можно выключить наблюдаемость, не трогая core
$COMPOSE --profile observability stop prometheus grafana node-exporter jaeger
```

Не используйте `docker compose ... down` для остановки наблюдаемости: это затронет весь
проект. Не изменяйте `docker-compose.prod.yml` под этот сценарий: все команды выше
используют уже существующие сервисы, профили и `mem_limit`.

## 10. Краткая шпаргалка по k6-сценариям

| `SCENARIO` | Назначение | Ключевые env |
| --- | --- | --- |
| `read` | этап 1, 5→25 VU | `READ_VUS`, `READ_RAMP_SECONDS`, `READ_HOLD_SECONDS` |
| `forecast` | этап 2 | `FORECAST_VUS`, `FORECAST_HOLD_SECONDS`, `FORECAST_NEGATIVE_EVERY` |
| `stampede-summary` | этап 1, stampede 50→1 SQL | `CACHE_COOLDOWN_SECONDS` |
| `stampede-wells` | этап 1, semaphore 2 | `CACHE_COOLDOWN_SECONDS`, `WELL_CODES` |
| `rag-search` | этап 4a, RAG-шаги | `RAG_SEARCH_VUS`, `RAG_SEARCH_DURATION_SECONDS` |
| `rag-burst` | этап 4b, 25→15+10 | `RAG_BURST_MODE=dry|valid`, `RAG_BURST_COOLDOWN_SECONDS`, `RATE_LIMIT_IP` |
| `chaos` | этап 5, пробы при отказе ClickHouse | `CHAOS_DURATION_SECONDS` |

Скрипт протестирован с `grafana/k6` v2.4.0. Для строгой воспроизводимости можно закрепить
`K6_IMAGE=grafana/k6:2.4.0`; для локального URL не забудьте
`--add-host=host.docker.internal:host-gateway`.
