# Эксплуатация GeoPulse (runbook)

Документ для работы на сервере: шпаргалка команд, деплой, откат, диагностика, бэкапы.

**Файлы-источники**

| Файл | Что взято |
| --- | --- |
| `deploy.sh` | все шаги деплоя, health-check, механизм отката |
| `docker-compose.prod.yml` | имена контейнеров, переменные, healthcheck'и |
| `Caddyfile` | домены входа и проксирование |
| `.github/workflows/pipeline.yml` | автоматический деплой по SSH, теги образов |
| `.env.example` | обязательные переменные |
| `scripts/bootstrap-server.sh` | подготовка сервера, UFW, `.env`, первый деплой |
| `scripts/backup-pg.sh` | дамп и ротация |
| `DEPLOY.md` | ручные шаги, восстановление из дампа |
| `src/GeoPulse.WebAPI/Controllers/HealthController.cs` | контракт `/health` |

## 1. Шпаргалка команд на сервере

Каталог проекта — `/opt/geopulse` (переопределяется `DEPLOY_DIR`). Пользователь деплоя — `deploy` (`sudo -u deploy ...`). Compose-файл прода — `docker-compose.prod.yml`.

```bash
cd /opt/geopulse
COMPOSE="docker compose -f docker-compose.prod.yml"
```

**Статус контейнеров**

```bash
$COMPOSE ps
# статус здоровья каждого контейнера одной строкой
for c in geopulse-postgres geopulse-kafka geopulse-clickhouse geopulse-qdrant \
         geopulse-consumer geopulse-chingest geopulse-webapi geopulse-caddy; do
  printf '%-24s %s\n' "$c" \
    "$(docker inspect -f '{{if .State.Health}}{{.State.Health.Status}}{{else}}{{.State.Status}}{{end}}' $c 2>/dev/null || echo missing)"
done
```

Ожидаемые имена: `geopulse-postgres`, `geopulse-kafka`, `geopulse-clickhouse`, `geopulse-qdrant`, `geopulse-consumer`, `geopulse-chingest`, `geopulse-webapi`, `geopulse-caddy`. Контейнер `geopulse-ingestion` одноразовый — в постоянном составе его быть не должно.

**Логи конкретного сервиса**

```bash
$COMPOSE logs -f --tail 100 webapi
$COMPOSE logs --tail 200 consumer
$COMPOSE logs --tail 200 chingest
$COMPOSE logs --tail 200 caddy
```

**Перезапуск сервиса**

```bash
$COMPOSE restart webapi          # мягкий рестарт
$COMPOSE up -d --force-recreate webapi   # пересоздать контейнер на текущем образе
```

**Проверка health**

```bash
# изнутри compose-сети (webapi наружу порт не публикует)
$COMPOSE exec -T caddy wget -q -O- http://webapi:5146/health
# через Caddy по домену (TLS)
curl -fsS https://<DOMAIN>/health
# резервный вход по IP
curl -fsS "http://<FALLBACK_IP>/health"
```

Ответ: `{"status":"ok","database":"up","checkedAtUtc":"..."}` — код 200. Если БД недоступна — код 503 и `"database":"down"`, `"status":"degraded"`. Проверяется **только PostgreSQL** (ClickHouse/Kafka/Qdrant в `/health` не участвуют); при падении ClickHouse `/health` вернёт 200, а `/api/Analytics/*` и `/api/Reports/*` — 500.

**Kafka**

```bash
$COMPOSE exec -T kafka /opt/kafka/bin/kafka-topics.sh --bootstrap-server localhost:29092 --list
$COMPOSE exec -T kafka /opt/kafka/bin/kafka-topics.sh --bootstrap-server localhost:29092 --describe --topic production-daily
# посмотреть, что попало в DLQ (первые 5 сообщений)
$COMPOSE exec -T kafka /opt/kafka/bin/kafka-console-consumer.sh \
  --bootstrap-server localhost:29092 --topic production-daily-dlq --from-beginning --max-messages 5
# SODIR-DLQ — аналогично
$COMPOSE exec -T kafka /opt/kafka/bin/kafka-console-consumer.sh \
  --bootstrap-server localhost:29092 --topic sodir-ingest-dlq --from-beginning --max-messages 5
# группы потребителей и лаг
$COMPOSE exec -T kafka /opt/kafka/bin/kafka-consumer-groups.sh --bootstrap-server localhost:29092 --describe --all-groups
```

**ClickHouse**

```bash
$COMPOSE exec -T clickhouse clickhouse-client --user "$CLICKHOUSE_USER" --password "$CLICKHOUSE_PASSWORD" \
  --query "select count() from gp.production_daily"   # ожидаемо 15 634 суточных строк
```

**Qdrant**

```bash
# готовность (тот же пробник, что в healthcheck контейнера)
$COMPOSE exec -T qdrant bash -c 'echo > /dev/tcp/127.0.0.1/6333 && echo ok'
# список коллекций через HTTP API (wget есть в образе clickhouse)
$COMPOSE exec -T clickhouse wget -qO- http://qdrant:6333/collections 2>/dev/null
```

**PostgreSQL**

```bash
$COMPOSE exec -T postgres psql -U "$POSTGRES_USER" -d "$POSTGRES_DB" -c "select count(*) from wells; select count(*) from daily_production;"
$COMPOSE exec -T postgres psql -U "$POSTGRES_USER" -d "$POSTGRES_DB" -c 'select "MigrationId" from "__EFMigrationsHistory" order by 1'
```

Переменные `POSTGRES_USER`, `POSTGRES_DB`, `CLICKHOUSE_USER`, `CLICKHOUSE_PASSWORD` берутся из `/opt/geopulse/.env` — подставьте значения или выполните `set -a; . ./.env; set +a` в текущей сессии.

## 2. Деплой

### 2.1 Как запускается автоматически

1. Пуш в `main` (или ручной запуск `workflow_dispatch`) → единый workflow `.github/workflows/pipeline.yml` (имя `CI/CD Pipeline`).
2. Jobs `build-and-test` (сборка solution, `dotnet format --verify-no-changes`, проверка EF-модели, `dotnet test`) и `frontend-check` (`node tests/frontend/webapp-check.js mixed` и `... empty`) должны завершиться успешно.
3. Job `build-and-push` объявляет `needs: [build-and-test, frontend-check]`, поэтому образы (`webapi`, `consumer`, `chingest`, `ingestion`) собираются только после зелёных тестов, и публикуются в ghcr.io с двумя тегами: короткий SHA (`${GITHUB_SHA::7}`) и `latest`.
4. Job `deploy` (`needs: [build-and-push]`, только для `main`, с `concurrency: production-deploy`) по SSH (`appleboy/ssh-action@v1.2.0`) выполняет на сервере:

```bash
export IMAGE_TAG="<короткий SHA>"
# df -h / до деплоя; пост-деплойная диагностика печатается через trap EXIT
print_disk() { echo "=== df -h / ($1) ==="; df -h / || true; }
trap 'print_disk "после деплоя"' EXIT
print_disk "до деплоя"
cd /opt/geopulse
git fetch origin main
git reset --hard origin/main   # отбрасывает случайные локальные правки tracked-файлов
bash ./deploy.sh
```

`df -h /` печатается в логе job'а до и после деплоя (пост-деплой — через `trap ... EXIT`, поэтому выводится и при падении `deploy.sh`). Секреты репозитория: `SSH_HOST`, `SSH_USER`, `SSH_PRIVATE_KEY` (порт в workflow жёстко `22`, таймаут 20 минут, `script_stop: true`).

Тот же workflow на каждый push/PR в `main` сначала собирает solution, гоняет `dotnet test` и проверку фронтенда (`node tests/frontend/webapp-check.js mixed` и `... empty`). На PR пайплайн на этом останавливается: jobs `build-and-push` и `deploy` ограничены условием `github.event_name != 'pull_request'`.

### 2.2 Что делает `deploy.sh` (10 шагов)

| Шаг | Действие |
| --- | --- |
| 1 | Предусловия: каталог `${DEPLOY_DIR:-/opt/geopulse}`, наличие `docker-compose.prod.yml`, `.env`, `.git`, `docker` и `docker compose`, непустой `DOMAIN` в `.env`; печатает `df -h /` до деплоя |
| 2 | Нормализует `IMAGE_TAG` (40-символьный SHA → 7 символов) и записывает в `.env` как `DOCKER_TAG`; предыдущее значение запоминает для отката |
| 3 | `git fetch origin main` + `git reset --hard origin/main`: рабочее дерево приводится к origin, случайные локальные правки отслеживаемых файлов отбрасываются (деплой не ломают); `.env`, `data/` и docker-тома не отслеживаются и не затрагиваются |
| 4 | `docker compose pull` — тянет образы нового тега |
| 5 | `up -d postgres kafka clickhouse`, ждёт healthy/running (postgres, clickhouse — до 120 с; Kafka — до 120 с) |
| 6 | Миграции EF Core **до** старта сервисов: если в `src/GeoPulse.Infrastructure/Migrations` миграций больше, чем записей в `__EFMigrationsHistory`, поднимается одноразовый контейнер `geopulse-migrator` на образе `consumer` (он применяет миграции при старте), скрипт ждёт нужного количества записей и удаляет контейнер |
| 7 | Идемпотентно создаёт топики `production-daily`, `production-daily-dlq`, `sodir-ingest`, `sodir-ingest-dlq` (`--if-not-exists`, `--partitions 3`, `--replication-factor 1`) и печатает список топиков |
| 8 | `docker compose up -d --remove-orphans` — поднимает/пересоздаёт сервисы на новом теге |
| 9 | Health-check `GET /health` до 60 с (30 попыток по 2 с): сначала через `caddy wget http://webapi:5146/health`, при неудаче — временный контейнер `curlimages/curl` в сети `geopulse-webapi`. Затем проверяет, что все 8 контейнеров `healthy`/`running` |
| 10 | Печатает `df -h /`, удаляет неиспользуемые образы и build cache старше 24 ч (`docker image prune -af --filter "until=24h"` и `docker builder prune -af --filter "until=24h"`), снова печатает `df -h /` и сводку: SHA, коммит, тег, предыдущий тег, домен, статусы контейнеров. Именные тома **не затрагиваются**: `docker volume prune` не выполняется |

Повторный запуск безопасен: `pull`/`up` идемпотентны, топики создаются с `--if-not-exists`, миграции пропускаются, если уже применены.

Параметры запуска (переменные окружения): `DEPLOY_DIR`, `IMAGE_TAG`, `BRANCH`, `COMPOSE_FILE`, `KAFKA_ATTEMPTS`, `MIGRATION_ATTEMPTS`, `HEALTH_ATTEMPTS`, `MIGRATOR_NAME`, `TOPIC_PARTITIONS`, `PG_CONTAINER`.

### 2.3 Как запустить вручную

```bash
cd /opt/geopulse
sudo -u deploy IMAGE_TAG=latest bash deploy.sh     # или IMAGE_TAG=<короткий SHA>
```

`deploy.sh` сам синхронизирует клон с `origin` (шаг 3: `git fetch` + `git reset --hard`), поэтому предварительный `git pull` не нужен — случайные локальные правки отслеживаемых файлов будут отброшены. Если reset обновил сам `deploy.sh`, скрипт перезапустится новой версией.

### 2.4 Как откатиться

Шаг 10 удаляет только неиспользуемые образы старше 24 ч, поэтому предыдущий тег обычно остаётся локально и откат — это смена тега в `.env` и повторный `up`. Если образ старше 24 ч уже удалён, `docker compose pull` снова подтянет его из ghcr. При **провале** деплоя шаг 10 не выполняется вовсе — старые образы остаются на месте. Именно последовательность ниже печатает `deploy.sh` при любом ненулевом коде возврата (`rollback_hint`):

```bash
cd /opt/geopulse
sed -i 's/^DOCKER_TAG=.*/DOCKER_TAG=<предыдущий короткий SHA>/' .env
docker compose -f docker-compose.prod.yml pull
docker compose -f docker-compose.prod.yml up -d --remove-orphans
curl -fsS https://<DOMAIN>/health   # или: docker compose -f docker-compose.prod.yml exec -T caddy wget -qO- http://webapi:5146/health
```

Предыдущий тег печатается в сводке деплоя (`пред. тег: <sha> (для отката)`) и в подсказке при провале. Миграции при откате **не откатываются** — схема БД остаётся на новой версии. Если релиз содержал несовместимую миграцию, откат кода недостаточен: см. раздел 4 (бэкап).

Альтернатива без правки `.env` — зафиксировать тег на один запуск: `IMAGE_TAG=<sha> bash deploy.sh` (скрипт всё равно перепишет `DOCKER_TAG`).

## 3. Диагностика типовых проблем

### 3.1 Сервис не поднялся после деплоя

Признак: `deploy.sh` завершился с кодом 1 и напечатал блок «ОТКАТ». Скрипт останавливается на health-check (шаг 9) или на проверке статусов контейнеров.

```bash
cd /opt/geopulse
docker compose -f docker-compose.prod.yml ps
docker compose -f docker-compose.prod.yml logs --tail 100 webapi
docker inspect -f '{{.State.Status}} / {{if .State.Health}}{{.State.Health.Status}}{{else}}no-healthcheck{{end}}' geopulse-webapi
```

Что смотреть по порядку:

| Симптом | Вероятная причина | Действие |
| --- | --- | --- |
| `geopulse-webapi` в `unhealthy`/`restarting`, в логах ошибки подключения к `postgres` | Postgres не поднялся или неверный `POSTGRES_PASSWORD` в `.env` | `logs postgres`, сверить `.env` и `docker-compose.prod.yml` |
| `webapi` падает с ошибкой «Не задана ConnectionStrings:ClickHouse» | не передана переменная `CLICKHOUSE_PASSWORD` | проверить `.env` (compose подставляет `${CLICKHOUSE_PASSWORD}`) |
| `consumer` падает на миграциях | шаг 6 не смог применить миграции либо БД недоступна | `logs consumer`, затем `select "MigrationId" from "__EFMigrationsHistory"` |
| контейнеры запущены, но `/health` отдаёт 503 | PostgreSQL недоступен приложению | `docker compose exec -T postgres pg_isready -U <POSTGRES_USER> -d <POSTGRES_DB>` |
| шаг 3 упал на `git fetch`/`git reset --hard` | нет доступа к origin (сеть/права клона) или сбой ФС; локальные правки tracked-файлов деплой больше не роняют — они отбрасываются | проверить доступ к GitHub и права клона в `/opt/geopulse`; `git -C /opt/geopulse status` |

После устранения причины повторить деплой; если нужно быстро вернуть прошлую версию — раздел 2.4.

### 3.2 Нет данных на сайте

Порядок проверки — от источника к экрану.

```bash
# 1. Данные в PostgreSQL (точечные страницы /api/wells, /api/wells/{code}/production)
docker compose -f docker-compose.prod.yml exec -T postgres \
  psql -U <POSTGRES_USER> -d <POSTGRES_DB> -c "select count(*) from daily_production; select count(*) from wells;"

# 2. Данные в ClickHouse (графики и отчёты; помесячные суммы считаются на лету)
docker compose -f docker-compose.prod.yml exec -T clickhouse clickhouse-client \
  --user <CLICKHOUSE_USER> --password <CLICKHOUSE_PASSWORD> -q "select count() from gp.production_daily"

# 3. API
curl -fsS https://<DOMAIN>/api/Analytics/summary
```

| Что видно | Причина | Действие |
| --- | --- | --- |
| `wells` и `daily_production` пусты | ingestion ни разу не запускался | `docker compose -f docker-compose.prod.yml run --rm ingestion [--source volve|sodir|all]` (профиль `init`, в постоянный состав не входит; по умолчанию Volve) |
| `geopulse-consumer` сразу `Exited`, в логах `ConsumeException: Subscribed topic not available` | в Kafka нет топика `production-daily`: подписка консьюмера топик не создаёт (KIP-361) | топик создаёт сам консьюмер при старте (ADR-015); если образ старый — `docker compose up -d --build consumer`, либо вручную: `kafka-topics.sh --bootstrap-server localhost:29092 --create --topic production-daily --partitions 1 --replication-factor 1 --if-not-exists` |
| PostgreSQL заполнен, ClickHouse пуст | `chingest` не работал или упал | `logs chingest`, затем `docker compose -f docker-compose.prod.yml restart chingest` |
| `/api/Analytics/summary` отдаёт нули | в ClickHouse нет суточных строк | проверить `select count() from gp.production_daily` (ожидаемо 15 634) |
| на карте нет маркеров | не загружен сид координат `well_locations` | `psql -U <POSTGRES_USER> -d <POSTGRES_DB> < sql/seed_well_locations.sql` |
| на карте нет линий траекторий | `well.trajectory` не пришли или таблица пуста | `select count(*) from well_trajectories;` и `logs consumer` |
| данные есть, но часть событий не дошла | сообщения в DLQ | команда чтения `production-daily-dlq` из раздела 1; причина — в заголовке `reason` |

### 3.3 Kafka недоступна

Признак: `consumer`/`chingest` в цикле падают или висят; `deploy.sh` падает на шаге 5 с сообщением «Kafka не ответила за 120 с».

```bash
docker compose -f docker-compose.prod.yml logs --tail 100 kafka
docker compose -f docker-compose.prod.yml exec -T kafka /opt/kafka/bin/kafka-topics.sh --bootstrap-server localhost:29092 --list
docker inspect -f '{{.State.Health.Status}}' geopulse-kafka
docker stats --no-stream
```

Типовые причины: не хватило памяти (лимит `768m`, heap `-Xmx384m`), не совпал `CLUSTER_ID` с данными в томе, повреждён лог после жёсткой остановки.

### 3.4 ClickHouse недоступен

Признак: `/health` отвечает 200 (он проверяет только PostgreSQL), но `/api/Analytics/*` и `/api/Reports/*` отдают 500.

```bash
docker compose -f docker-compose.prod.yml logs --tail 100 clickhouse
docker compose -f docker-compose.prod.yml exec -T clickhouse wget -qO- http://127.0.0.1:8123/ping
docker compose -f docker-compose.prod.yml exec -T clickhouse clickhouse-client \
  --user <CLICKHOUSE_USER> --password <CLICKHOUSE_PASSWORD> -q "show databases"
```

Типовые причины: OOM (лимит `1536m`, изнутри процесс ограничен `max_server_memory_usage` 1.4 ГиБ), неверный `CLICKHOUSE_PASSWORD` в `.env` (тогда падают `chingest`, `webapi`), таблицы ещё не созданы — их создаёт `chingest` при старте, отдельных DDL-скриптов в репозитории нет.

### 3.5 Проблема с TLS-сертификатом Caddy

Признак: `https://<DOMAIN>` отдаёт ошибку сертификата либо Caddy в цикле запрашивает сертификат.

```bash
docker compose -f docker-compose.prod.yml logs --tail 200 caddy
curl -vI https://<DOMAIN>/ 2>&1 | head -30
```

Проверить по порядку:

1. `DOMAIN` в `.env` заполнен и **указывает на IP этого сервера** (DuckDNS); в `Caddyfile` он подставляется как `{$DOMAIN}` — без схемы и без завершающего `/`.
2. Порты 80 и 443 открыты: `sudo ufw status verbose` (ожидаются `80/tcp ALLOW` и `443/tcp ALLOW`), а также у облачного провайдера.
3. Caddy может писать сертификаты: тома `caddy_data` (`/data`) и `caddy_config` (`/config`).
4. Пока DNS/сертификат недоступны, работает резервный вход `http://<FALLBACK_IP>/` — отдельный блок `http://{$FALLBACK_IP}` без TLS. Если `FALLBACK_IP` пуст, блок превращается в catch-all на порту 80.
5. Rate limit Let's Encrypt: повторные неудачные попытки упираются в лимит — в логах Caddy будет явное сообщение; подождите или временно используйте вход по IP.

## 4. Бэкапы PostgreSQL

> **Автобэкап в репозитории не настроен.** Есть только скрипт `scripts/backup-pg.sh` и пример строки cron в `DEPLOY.md`. Пока cron не добавлен на сервере, резервные копии **не создаются** — это нужно сделать один раз руками.

Что делает скрипт (проверяется по файлу):

* `docker exec geopulse-postgres pg_dump -U <user> -d <db> -Fc` — custom-формат, сжатый; пароль не нужен, дамп делается внутри контейнера от имени пользователя БД;
* имя файла: `geopulse-YYYYMMDD-HHMMSS.dump` в каталоге бэкапов;
* каталог по умолчанию — `<корень репозитория>/backup`, можно передать первым аргументом;
* ротация: оставляет последние **14** дампов (`ls ... | sort | head -n -14 | xargs -r rm -f`);
* параметры окружения: `POSTGRES_DB` (по умолчанию `geopulse_core`), `POSTGRES_USER` (по умолчанию `geopulse`), `POSTGRES_CONTAINER` (по умолчанию `geopulse-postgres`).

Разовый запуск:

```bash
cd /opt/geopulse
mkdir -p /opt/geopulse/backup
bash scripts/backup-pg.sh /opt/geopulse/backup
```

Ежедневный бэкап в 02:30 — строка из `DEPLOY.md`, устанавливается через `crontab -e` (пользователь `deploy`, каталог `/opt/geopulse/backup` должен быть ему доступен на запись):

```
30 2 * * * cd /opt/geopulse && bash scripts/backup-pg.sh /opt/geopulse/backup >> /var/log/geopulse-backup.log 2>&1
```

Восстановление:

```bash
docker exec -i geopulse-postgres pg_restore -U <POSTGRES_USER> -d <POSTGRES_DB> --clean --if-exists < backup/geopulse-<STAMP>.dump
```

Куда складывать: локально в `/opt/geopulse/backup` (каталог `backup/` в `.gitignore`). Вынос копий за пределы сервера (S3, `rsync` на другую машину) в проекте **не реализован**.

Что **не** покрыто бэкапом: ClickHouse (`gp.*` восстанавливается переигрыванием Kafka), тома Kafka (`kafkadata` — см. раздел 7), том `caddy_data` (сертификаты Caddy выпустит заново), файл `.env` (см. пункт ниже).

**`.env` бэкапится отдельно.** Файл лежит вне репозитория и содержит `DOMAIN`, `POSTGRES_PASSWORD`, `CLICKHOUSE_PASSWORD`, `DOCKER_TAG`. `scripts/backup-pg.sh` его **не** покрывает: скрипт делает только `pg_dump` внутри контейнера `geopulse-postgres`. Без `.env` стек не поднимется на новом сервере, поэтому копия ведётся вручную и хранится вне сервера (менеджер паролей или зашифрованный архив).

## 5. Мониторинг диска и ресурсов

Сервер демо — 1 vCPU / 3 ГБ RAM / 32 ГБ диск (плюс swap), поэтому место на диске и память исчерпываются первыми.

```bash
# свободное место и inode на хосте
df -h
df -i

# образы, контейнеры, тома и кэш сборки: сводка и детализация
docker system df
docker system df -v

# потребление CPU/памяти по контейнерам одним снимком (без интерактива)
docker stats --no-stream

# размеры томов проекта (pgdata / chdata / caddy_*)
sudo du -sh /var/lib/docker/volumes/geopulse_*
```

Ориентиры: при свободном месте меньше ~3 ГБ — разбор `docker system df -v`; безопасная ручная очистка — `docker image prune -af --filter "until=24h"` и `docker builder prune -af --filter "until=24h"`. **`docker volume prune` не запускать никогда** — это удалит данные postgres/clickhouse/qdrant/embeddings. Рост `geopulse_chdata` — это суточные строки ClickHouse, рост `geopulse_pgdata` — `daily_production`, `well_trajectories` и индексы.

### 5.1 Ротация логов контейнеров

Цель: ограничить рост логов, чтобы циклы ретраев (`restart: unless-stopped`, `restart: on-failure`) не забили диск. Требуемая настройка — для всех сервисов обоих compose-файлов:

```yaml
logging:
  driver: json-file
  options:
    max-size: "10m"
    max-file: "3"
```

**Текущее состояние:** в `docker-compose.yml` и `docker-compose.prod.yml` блоки `logging` пока **не заданы**, поэтому размер логов ограничен только `daemon.json` хоста. Проверить фактические размеры:

```bash
sudo du -sh /var/lib/docker/containers/*/*-json.log | sort -h | tail -5
```

Ротация (`json-file`, `max-size: 10m`, `max-file: 3`) в compose пока не задана — размер логов ограничен только `daemon.json` хоста; блоки `logging` следует добавить при ближайшей правке compose.

### 5.2 Лимиты памяти контейнеров

Из `docker-compose.prod.yml` (`mem_limit` — верхняя граница, а не резервирование памяти):

| Сервис | `mem_limit` | Особенности | Признак исчерпания |
| --- | --- | --- | --- |
| `postgres` | `256m` | БД небольшая: ~15 тыс. строк добычи плюс справочники | `OOMKilled: true` в `docker inspect`; `restart: unless-stopped` поднимает контейнер заново |
| `kafka` | `768m` | JVM heap ограничен отдельно: `KAFKA_HEAP_OPTS=-Xmx384m` | то же: `OOMKilled`, затем перезапуск |
| `clickhouse` | `1536m` | плюс `ulimits.nofile` 262144; изнутри ограничен `max_server_memory_usage` 1.4 ГиБ (потолок cgroup выше внутреннего лимита — запас на page cache) | то же: `OOMKilled`, затем перезапуск |
| `qdrant` | `450m` | векторное хранилище RAG: коллекция `geopulse_docs` (1024 измерения, Cosine) | то же: `OOMKilled`, затем перезапуск |
| `embeddings` | `550m` | self-hosted CPU-эмбеддер `bge-m3-Q4_K_M.gguf` (~420 МиБ) + оверхед llama.cpp | то же: `OOMKilled`, затем перезапуск |
| `consumer` | `256m` | .NET-сервис, читает Kafka и пишет в PostgreSQL | то же: `OOMKilled`, затем перезапуск |
| `chingest` | `256m` | .NET-сервис, пишет в ClickHouse и Qdrant | то же: `OOMKilled`, затем перезапуск |
| `webapi` | `384m` | .NET-сервис + ONNX Runtime реранкер, healthcheck `/health` каждые 10 с | то же: `OOMKilled`, затем перезапуск |
| `caddy` | `64m` | TLS и проксирование на `webapi:5146`; держит сертификаты, буферы и лог | то же: `OOMKilled`, затем перезапуск |
| `ingestion` | не задан | одноразовый запуск (`profiles: ["init"]`, `--source volve|sodir|all`) | лимита нет — следить через `docker stats` |

Сервисы профиля `observability` (`prometheus` 256m, `grafana` 192m, `node-exporter` 64m, `jaeger` 256m) поднимаются отдельно и в бюджет основного стека не входят. Сумма потолков cgroup: основной стек — `4520m` (~4.41 ГиБ), с observability — `5288m` (~5.16 ГиБ); `mem_limit` — предохранительные потолки, фактический RSS стека ~1.7 ГБ.

Проверка, был ли контейнер убит по памяти:

```bash
docker inspect -f '{{.Name}} OOMKilled={{.State.OOMKilled}} restarts={{.RestartCount}}' \
  $(docker compose -f docker-compose.prod.yml ps -q)
```

`restart: unless-stopped` перезапускает упавший контейнер, поэтому единственный след OOM может остаться только в `OOMKilled`/`RestartCount`.

### 5.3 Инцидент: переполнение диска образами и build cache

**Симптом:** после серии CI/CD-деплоев свободное место на VPS (30 ГБ) дошло до 0%, и контейнеры `postgres` и `caddy` упали в рестарт — stateful-сервисы не смогли писать в тома, edge-прокси перестал обслуживать трафик. Диагностики диска в логах деплоя не было, поэтому переполнение заметили только по упавшим контейнерам.

**Причина:** каждый релиз публикует 4 образа (`webapi`, `consumer`, `chingest`, `ingestion`) с тегами short SHA и `latest`, а сервер тянет их через `docker compose pull`. Старые теги оставались локально; `docker image prune -f` удалял только висячие (dangling) образы, а образ с тегом short SHA таковым не является. За десятки релизов образы и build cache заняли почти весь диск.

**Исправление (автоматизировано в CI/CD):**

1. `deploy.sh` (шаг 10, **после** health-check всех контейнеров) выполняет `docker image prune -af --filter "until=24h"` и `docker builder prune -af --filter "until=24h"`. Свежие образы (моложе 24 ч) остаются для быстрого отката; при провале деплоя очистка не запускается.
2. Именные тома не затрагиваются: `docker volume prune` **не используется**. Тома `geopulse_pgdata` (Postgres), `geopulse_chdata` (ClickHouse), `geopulse_qdrantdata` (Qdrant), `geopulse_embeddings_data` (веса эмбеддера), `geopulse_kafkadata` и `geopulse_caddy_*` остаются нетронутыми.
3. `df -h /` печатается до и после деплоя: в `deploy.sh` (шаги 1 и 10) и в job `deploy` workflow `pipeline.yml` (пост-деплой — через `trap ... EXIT`, поэтому выводится и при падении). Заполнение диска теперь видно в логах каждого релиза.

Ручная проверка после деплоя: `docker system df` — размер образов и build cache должен оставаться ограниченным, а `df -h /` — показывать свободное место.

## 6. Нагрузочная проверка (запланировано)

Раздел зарезервирован: замеры ещё не проводились, таблица фиксирует план сценариев.

> Исполняемый сценарий из пяти этапов (OLTP/OLAP/отчёты, прогноз, Kafka-трейсинг,
> RAG/rate limiter и chaos с остановкой ClickHouse), k6-скрипт и чек-лист скриншотов:
> [load-chaos-testing.md](load-chaos-testing.md) и
> [scripts/loadtest/k6-geopulse.js](../scripts/loadtest/k6-geopulse.js).

| Сценарий | Что проверяем | Как | Статус |
| --- | --- | --- | --- |
| Полный импорт фонда | время от старта `ingestion` до полного набора суточных строк в PostgreSQL и ClickHouse | `docker compose -f docker-compose.prod.yml run --rm ingestion` + опрос `select count() from gp.production_daily` | в фазе нагрузочного тестирования |
| k6: карта и карточка скважины | p95 времени ответа `GET /api/wells`, `/api/wells/{npdWellBoreCode}`, `/trajectory`, `/production` | k6-сценарий через Caddy по домену | в фазе нагрузочного тестирования |
| k6: отчёты | p95 и объём ответа `GET /api/Reports/monthly.xlsx`, `monthly.csv`, `/wells/{npdWellBoreCode}.xlsx` | k6-сценарий через Caddy по домену | в фазе нагрузочного тестирования |
| Отказ ClickHouse | поведение `/api/Analytics/*` и `/health` при недоступной аналитике | `docker compose -f docker-compose.prod.yml stop clickhouse`, затем серия запросов | в фазе нагрузочного тестирования |

## 7. Операционные политики

1. **Бэкап PostgreSQL — вручную через cron.** Автобэкап не автоматизирован: скрипт `scripts/backup-pg.sh` есть, но cron-строка (ежедневно в 02:30) устанавливается один раз вручную через `crontab -e` пользователя `deploy` (строка — в разделе 4). `bootstrap-server.sh` cron не ставит.
2. **Хранение бэкапов.** Копии кладутся локально в `/opt/geopulse/backup` (каталог в `.gitignore`); вынос за пределы сервера (S3/rsync) в проекте не реализован и остаётся ответственностью оператора.
3. **Восстановление ClickHouse — переигрывание Kafka.** Отдельного бэкапа ClickHouse нет: суточные строки переигрываются из топика `production-daily` (консьюмеры идемпотентны), помесячная аналитика считается на лету. Сценарий применим, пока данные Kafka не потеряны (том `kafkadata`).
4. **Тома Kafka сохраняются.** Данные брокера живут в именованном томе `kafkadata` (объявлен в `volumes:` `docker-compose.prod.yml`), поэтому пересоздание контейнера `kafka` не теряет топики и офсеты.
5. **Порт SSH — 22.** Job `deploy` в `pipeline.yml` использует порт `22` жёстко; `SSH_PORT` (по умолчанию 22) в `bootstrap-server.sh` влияет только на подготовку сервера (UFW и первый SSH-тест). CI-деплой предполагает SSH на 22.
6. **Мониторинг.** Внешнего uptime-мониторинга и алертов (по `/health`, размеру DLQ, диску) нет — проверки выполняются только внутри `deploy.sh` в момент релиза, плюс `df -h /` до/после деплоя в логе job'а. Ручной контроль — команды разделов 1 и 5.
7. **Миграции EF Core — только вперёд.** Откат меняет тег образа, `Down`-миграции не запускаются. Несовместимые изменения схемы откатываются восстановлением из дампа (раздел 4), а не миграцией вниз.
8. **Очистка Docker — автоматическая и без томов.** Шаг 10 `deploy.sh` после health-check удаляет образы и build cache старше 24 ч (`docker image prune -af --filter "until=24h"`, `docker builder prune -af --filter "until=24h"`). `docker volume prune` запрещён: именные тома с данными Postgres/ClickHouse/Qdrant/embeddings/Kafka не должны затрагиваться никогда.

Последняя сверка с кодом: 2026-12-19
