# Домен и данные GeoPulse

**Файлы-источники**

| Файл | Что взято |
| --- | --- |
| `src/GeoPulse.Infrastructure/Migrations/*.cs` | DDL PostgreSQL: таблицы, типы, ключи, индексы |
| `src/GeoPulse.Infrastructure/CoreDbContext.cs`, `Entities/*.cs` | модель EF Core, имена колонок (snake_case), связи |
| `src/GeoPulse.Core/Models/*.cs` | доменные модели и их семантика |
| `src/GeoPulse.Core/Events/*.cs` | поля событий, типы, версия схемы |
| `src/GeoPulse.CHIngest/CHIngestService.cs` | DDL ClickHouse: таблицы, движки, `ORDER BY` |
| `src/GeoPulse.Ingestion.Service/IngestionService.cs`, `TrajectoryParser.cs` | какие колонки Excel и поля WITSML читаются |
| `src/GeoPulse.WebAPI/Reports/ReportMetrics.cs`, `web/app.js` | формулы обводнённости и доли |
| `sql/seed_well_locations.sql` | координаты устьев и датум |
| `data/Volve_Production_data/license.txt` | лицензия исходного набора |

## 1. Предметная область

| Понятие | Как представлено в решении |
| --- | --- |
| Месторождение | Volve — поле `field` в `wells` (`NPD_FIELD_NAME` из Excel); SODIR — справочник `sodir_fields` с контуром `geometry_geojson`. |
| Скважина / ствол | Строка в `wells`. В Volve одна запись = один ствол (`NPD_WELL_BORE_CODE`), поэтому «скважина» и «ствол» в коде не различаются: `Well`, `WellId`, `npdWellBoreCode`. |
| Натуральный ключ | `npdWellBoreCode` — код ствола в Норвежском нефтяном директорате. Уникален (`IX_wells_npd_well_bore_code`), используется в URL API и в ключе сообщений Kafka. |
| Тип скважины | `type` — самое частое значение `WELL_TYPE` (`OP` — добывающая, `WI` — нагнетательная). |
| Суточная добыча | Строка в `daily_production` / `gp.production_daily`: дата + 13 числовых показателей. |
| Помесячная добыча | Агрегат считается на лету из `gp.production_daily` (FINAL): сумма объёмов и `count()` суток за (скважина, год, месяц); предвычисленной таблицы нет (ADR-016). |
| Устье | Координаты WGS84 в `well_locations`: для Volve — 1:1 к `wells`, для SODIR — `source_system = 'sodir'`, `external_id = npdidWellbore`. |
| Траектория | Замеры в `well_trajectories` (MD, TVD, зенитный угол, азимут, Easting/Northing в ED50/UTM31N) — ломаная на карте. |
| Забой | `well_trajectory_meta.td_md` / `td_tvd` — из заголовка выгрузки (`Bottom Hole MD/TVD`). |
| Обводнённость (WaterCut) | Расчётная величина, в БД не хранится. |
| Доля в добыче месторождения | Расчётная величина, в БД не хранится. |

### 1.1 Обводнённость (WaterCut)

Формула реализована дважды и совпадает: `ReportMetrics.WaterCutPct` (сервер, отчёты XLSX/CSV) и `waterCutPct` в `web/app.js` (панель скважины):

```csharp
// src/GeoPulse.WebAPI/Reports/ReportMetrics.cs
private static double WaterCutPct(double oil, double water)
{
    var total = oil + water;
    return total <= 0 ? 0 : water / total * 100;
}
```

```javascript
// web/app.js
function waterCutPct(oil, water) {
  const total = oil + water;
  return total > 0 ? (water / total) * 100 : 0;
}
```

То есть **WaterCut = вода / (нефть + вода) × 100**, при `нефть + вода ≤ 0` результат — `0`. Газ и закачка в формулу не входят.

На карте (`web/app.js`) обводнённость показывается **за последний месяц, в котором была добыча нефти** (`stats.lastOilMonth`), с подписью месяца. В отчётах — за каждый календарный месяц и по месторождению в целом.

### 1.2 Доля в добыче месторождения

```csharp
// src/GeoPulse.WebAPI/Reports/ReportMetrics.cs
private static double SharePct(double oil, double totalOil)
{
    return totalOil <= 0 ? 0 : oil / totalOil * 100;
}
```

`totalOil` — `sum(oil_vol)` по всему `gp.production_daily` (запрос `GetSummaryAsync`, чтение с `FINAL`; предвычисленной таблицы агрегатов нет — ADR-016). В панели скважины на карте (`web/app.js`) знаменатель берётся из `GET /api/Analytics/summary` (`loadFieldTotalOil`), числитель — сумма `oilVolSum` по скважине.

### 1.3 Пик добычи и период работы

Считаются только на клиенте (`web/app.js`, `wellStats`), по месяцам, где `oilVolSum > 0`:

* **пик** — месяц с максимальным `oilVolSum`;
* **период** — от первого до последнего такого месяца.

## 2. Схема PostgreSQL

База — `geopulse_core`, владелец `geopulse`. Все имена колонок в snake_case (правило `CoreDbContext.ApplySnakeCaseNames`). Миграции применяет `Consumer` при старте; вручную — `dotnet ef database update`.

### 2.1 `wells` (миграция `20261101075757_Initial`)

| Колонка | Тип | Ограничения |
| --- | --- | --- |
| `id` | `integer` | PK, identity (`NpgsqlValueGenerationStrategy.IdentityByDefaultColumn`) |
| `npd_well_bore_code` | `integer` | NOT NULL, уникальный индекс `IX_wells_npd_well_bore_code` |
| `name` | `character varying(100)` | NOT NULL |
| `field` | `character varying(100)` | NOT NULL |
| `type` | `character varying(20)` | NOT NULL |

### 2.2 `daily_production` (миграция `20261101075757_Initial`)

| Колонка | Тип | Ограничения |
| --- | --- | --- |
| `id` | `uuid` | PK |
| `well_id` | `integer` | NOT NULL, FK → `wells.id`, `fk_daily_production_wells`, `ON DELETE CASCADE` |
| `date` | `date` | NOT NULL |
| `on_stream_hrs` | `double precision` | NULL |
| `avg_downhole_pressure` | `double precision` | NULL |
| `avg_downhole_temperature` | `double precision` | NULL |
| `avg_dp_tubing` | `double precision` | NULL |
| `avg_annulus_pressure` | `double precision` | NULL |
| `avg_choke_size` | `double precision` | NULL |
| `avg_whp` | `double precision` | NULL |
| `avg_wht` | `double precision` | NULL |
| `dp_choke_size` | `double precision` | NULL |
| `oil_vol` | `double precision` | NULL |
| `gas_vol` | `double precision` | NULL |
| `water_vol` | `double precision` | NULL |
| `water_injection_vol` | `double precision` | NULL |

Уникальный индекс `IX_daily_production_well_id_date` по (`well_id`, `date`) — на него опирается идемпотентный `ON CONFLICT (well_id, date) DO NOTHING`.

### 2.3 `well_locations` (миграции `20261102182938_AddWellLocations`, `20261215141503_AddSodirWellLocations`)

| Колонка | Тип | Ограничения |
| --- | --- | --- |
| `id` | `integer` | PK, identity (`IdentityByDefaultColumn`) |
| `well_id` | `integer` | NULL, FK → `wells.id`, `fk_well_locations_wells`, `ON DELETE CASCADE`; уникальный индекс `IX_well_locations_well_id` (для Volve — 1:1, для SODIR — NULL) |
| `source_system` | `character varying(32)` | NOT NULL, по умолчанию `volve` (`volve` / `sodir`) |
| `external_id` | `character varying(64)` | NULL — код ствола SODIR (`npdidWellbore`) |
| `well_name` | `character varying(128)` | NULL |
| `field_name` | `character varying(128)` | NULL |
| `well_purpose` | `character varying(64)` | NULL |
| `latitude` | `double precision` | NOT NULL (WGS84, градусы) |
| `longitude` | `double precision` | NOT NULL (WGS84, градусы) |
| `source` | `text` | NOT NULL — файл-источник и преобразование |

Таблица объединяет устья Volve и SODIR; для SODIR идемпотентность обеспечивает частичный уникальный индекс `IX_well_locations_source_system_external_id` по (`source_system`, `external_id`) `WHERE external_id IS NOT NULL`. В `CoreDbContext` связь 1:1 с `wells` сохранена для Volve, строки SODIR имеют `well_id = NULL`.

### 2.4 `well_trajectories` (миграция `20261103070827_AddWellTrajectories`)

| Колонка | Тип | Ограничения |
| --- | --- | --- |
| `well_id` | `integer` | составной PK, FK → `wells.id`, `fk_well_trajectories_wells`, `ON DELETE CASCADE` |
| `md` | `double precision` | составной PK (MD, м) |
| `tvd` | `double precision` | NOT NULL |
| `inclination` | `double precision` | NOT NULL (градусы) |
| `azimuth` | `double precision` | NOT NULL (градусы) |
| `easting` | `double precision` | NOT NULL (ED50 / UTM 31N, м) |
| `northing` | `double precision` | NOT NULL (ED50 / UTM 31N, м) |

PK (`well_id`, `md`) — на неё опирается `ON CONFLICT (well_id, md) DO NOTHING`.

### 2.5 `well_trajectory_meta` (миграция `20261103070827_AddWellTrajectories`)

| Колонка | Тип | Ограничения |
| --- | --- | --- |
| `well_id` | `integer` | PK и FK → `wells.id`, `fk_well_trajectory_meta_wells`, `ON DELETE CASCADE` (1:1) |
| `td_md` | `double precision` | NULL (Bottom Hole MD, м) |
| `td_tvd` | `double precision` | NULL (Bottom Hole TVD, м) |

Апсертится (`ON CONFLICT (well_id) DO UPDATE`), поэтому переимпорт обновляет глубины забоя.

### 2.6 `sodir_wellbores` (миграция `20261213115730_AddSodirWellbores`)

| Колонка | Тип | Ограничения |
| --- | --- | --- |
| `id` | `integer` | PK, identity (`IdentityByDefaultColumn`) |
| `npd_well_bore_code` | `integer` | NOT NULL, уникальный индекс `IX_sodir_wellbores_npd_well_bore_code` |
| `wellbore_name` | `character varying(200)` | NOT NULL |
| `well_name` | `character varying(200)` | NOT NULL |
| `operator` | `character varying(200)` | NOT NULL |
| `production_licence` | `character varying(50)` | NULL |
| `status` | `character varying(50)` | NULL |
| `purpose` | `character varying(50)` | NULL |
| `content` | `character varying(50)` | NULL |
| `well_type` | `character varying(50)` | NULL |
| `category` | `character varying(20)` | NOT NULL (`development` / `exploration`) |
| `field` | `character varying(100)` | NULL |
| `discovery` | `character varying(200)` | NULL |
| `entry_date` | `date` | NULL |
| `completion_date` | `date` | NULL |
| `kelly_bush_elevation` | `double precision` | NULL (высота стола ротора, м) |
| `water_depth` | `double precision` | NULL (глубина воды, м) |
| `kick_off_point` | `double precision` | NULL (точка отхода, м) |
| `final_vertical_depth` | `double precision` | NULL (TVD, м) |
| `total_depth` | `double precision` | NULL (MD, м) |
| `geodetic_datum` | `character varying(50)` | NULL (исходный датум ED50) |
| `latitude` | `double precision` | NULL (WGS84, градусы) |
| `longitude` | `double precision` | NULL (WGS84, градусы) |
| `main_area` | `character varying(100)` | NULL |
| `drilling_facility` | `character varying(200)` | NULL |

Таблица объединяет `wellbore_development_all.csv` и `wellbore_exploration_all.csv`; координаты хранятся уже в WGS84 (пересчёт ED50 → WGS84 выполнен на этапе импорта через `CoordinateTransform.Ed50DegreesToWgs84`). Натуральный ключ — `npd_well_bore_code`, на него опирается `ON CONFLICT (npd_well_bore_code) DO UPDATE` в `SodirConsumerWorker`. С таблицей `wells` (контур Volve) связей нет — контуры разделены на уровне таблиц и топиков.

### 2.7 `sodir_fields`, `sodir_licences`, `sodir_wellbore_formation_tops` (миграции `20261214084950_AddSodirFieldsLicencesFormationTops`, `20261215113924_AddSodirPolygonGeometry`)

| Таблица | Натуральный ключ | Назначение |
| --- | --- | --- |
| `sodir_fields` | `npdid_field` (уникальный) | справочник месторождений (`field.csv`) + контур `geometry_geojson` (`jsonb`) из `map_fields.csv` |
| `sodir_licences` | `npdid_licence` (уникальный) | справочник лицензий (`licence.csv`) + геометрия активной лицензии `geometry_geojson` (`jsonb`) из `map_licences.csv` |
| `sodir_wellbore_formation_tops` | композит `(npd_well_bore_code, top_depth, bottom_depth, name)` | литостратиграфические горизонты (`wellbore_formation_top.csv`) |

`geometry_geojson` — nullable `jsonb` **без PostGIS** (экономия RAM на 3 ГБ VPS): хранит готовый GeoJSON `Polygon`/`MultiPolygon` в WGS84. Входные WKT `map_licences.csv`/`map_fields.csv` — ED50 geographic (EPSG:4230, `.prj` = `GCS_European_1950`), пересчёт вершин выполняется `CoordinateTransform.Ed50DegreesToWgs84`, координаты округляются до 7 знаков (`WktGeoJson`). Геометрия пишется отдельными событиями `sodir.licence.polygon` / `sodir.field.polygon` и при upsert обновляет **только** `geometry_geojson` (`ON CONFLICT DO UPDATE SET geometry_geojson = EXCLUDED.geometry_geojson`), поэтому табличные события `sodir.licence` / `sodir.field` её не перезатирают (и наоборот). Активные лицензии отбираются на импорте по `prlStatus == "ACTIVE"` (в текущем экстракте `prlDateValidTo` заполнена всегда), несколько активных блоков одного `prlNpdidLicence` сливаются в `MultiPolygon`.

## 3. Схема ClickHouse

База — `gp`. Все три таблицы создаются самим сервисом: `ClickHouseSchema` (`src/GeoPulse.ClickHouse/ClickHouseSchema.cs`) содержит DDL базы и таблиц, а `ClickHouseSchema.EnsureAsync` выполняет `CREATE DATABASE IF NOT EXISTS gp` и `CREATE TABLE IF NOT EXISTS` при старте `CHIngest`, поэтому отдельного DDL-файла в репозитории нет.

### 3.1 `gp.production_daily`

```
ENGINE = ReplacingMergeTree ORDER BY (npd_well_bore_code, date)
```

| Колонка | Тип |
| --- | --- |
| `well_id` | `UInt32` |
| `npd_well_bore_code` | `UInt32` |
| `date` | `Date` |
| `oil_vol`, `gas_vol`, `water_vol`, `water_injection_vol` | `Float64` |
| `on_stream_hrs`, `avg_downhole_pressure`, `avg_downhole_temperature`, `avg_dp_tubing`, `avg_annulus_pressure`, `avg_choke_size`, `avg_whp`, `avg_wht`, `dp_choke_size` | `Float64` |

Ключ сортировки — (`npd_well_bore_code`, `date`), хотя `well_id` тоже хранится: дедупликация `ReplacingMergeTree` идёт по ключу сортировки, а не по `well_id`. Чтение обязано идти с `FINAL` — так его делает `ClickHouseAnalyticsService`: помесячные суммы считаются на лету из `gp.production_daily FINAL` (ADR-016).

### 3.2 `gp.wells`

```
ENGINE = ReplacingMergeTree ORDER BY npd_well_bore_code
```

| Колонка | Тип |
| --- | --- |
| `npd_well_bore_code` | `UInt32` |
| `name`, `field`, `type` | `String` |
| `well_id` | `UInt32` |

Заполняется из событий `well.registered` (резолв `well_id` берётся из PostgreSQL). В запросах API эта таблица не участвует — справочник скважин всегда читается из PostgreSQL.

### 3.3 `gp.field_production_monthly`

```
ENGINE = ReplacingMergeTree ORDER BY (npd_information_carrier, year, month)
```

| Колонка | Тип |
| --- | --- |
| `npd_information_carrier` | `UInt32` |
| `carrier_name` | `String` |
| `year` | `UInt16` |
| `month` | `UInt8` |
| `oil_net_mill_sm3` | `Float64` (нефть, млн Sm³) |
| `gas_net_bill_sm3` | `Float64` (газ, млрд Sm³) |
| `ngl_net_mill_sm3` | `Float64` (NGL, млн Sm³) |
| `condensate_net_mill_sm3` | `Float64` (конденсат, млн Sm³) |
| `oe_net_mill_sm3` | `Float64` (нефтяной эквивалент, млн Sm³) |
| `produced_water_mill_sm3` | `Float64` (вода, млн Sm³) |

Заполняется `SodirCHIngestWorker` из событий `sodir.field.production.monthly` (CSV `field_production_monthly.csv`). Дедупликация `ReplacingMergeTree` — по ключу сортировки (`npd_information_carrier`, `year`, `month`). `null` из события записывается как `0` (`Float(null) → "0"`), поэтому «нет данных» и «ноль» в ClickHouse неразличимы. В REST API `/api/*` таблица не участвует: SODIR-добыча адресуется по information carrier (месторождение/открытие), а не по стволам. MCP-инструмент `get_production_metrics` читает её через порт `ISodirProductionReader` (адаптер `SodirProductionReader`, поиск по `carrier_name` без учёта регистра, `FINAL`).

## 4. Топики Kafka

| Топик |
| --- |
| `production-daily` |
| `production-daily-dlq` |
| `sodir-ingest` |
| `sodir-ingest-dlq` |

Назначение, producers/consumers, партиции и ключ сообщения — в [docs/architecture.md, §4](architecture.md).

## 5. Источник данных: датасет Volve

Лицензия — **Equinor Open Data Licence** (CC BY-NC-SA 4.0), текст лежит в `data/Volve_Production_data/license.txt`. Источник: <https://www.equinor.com/energy/volve-data-sharing>.

### 5.1 Что лежит в репозитории

| Путь | Формат | Используется |
| --- | --- | --- |
| `data/Volve_Production_data/Volve production data.xlsx` | XLSX, листы `Daily Production Data` и `Monthly Production Data` | да — только лист `Daily Production Data` (`IngestionService.DailySheetName`) |
| `data/Volve_Production_data/license.txt` | текст лицензии | нет (юридическая атрибуция) |
| `data/Volve_Well_technical_data/WellWellbore/<скважина>/<ствол>/*_ACTUAL` | плоский текст (survey) | да — траектории, забои |
| `data/Volve_Well_technical_data/EDM.XML/`, `Daily Drilling Report - *`, `StressCheck/`, `Wellcat/`, `Site/` и др. | XML/PDF/HTML/бинарные | нет — исключены в `.gitignore` и `.dockerignore`, парсером не читаются |

В репозиторий и в образ `geopulse-ingestion` попадают только production-xlsx и `WellWellbore` (см. `.gitignore`, `.dockerignore`, `src/GeoPulse.Ingestion.Service/Dockerfile`). Пути заданы в `appsettings.json`:

```json
"Volve": {
  "ProductionWorkbook": "data/Volve_Production_data/Volve production data.xlsx",
  "WellboreRoot": "data/Volve_Well_technical_data/WellWellbore"
}
```

Относительные пути разрешаются через `Path.GetFullPath` от текущей рабочей директории; в контейнере данные скопированы в `/app/data/...`.

### 5.2 Что именно импортирует ingestion-джоба

**Шаг 1 — Excel.** Читается лист `Daily Production Data` (заголовок — первая строка). Используемые колонки (имена — как в файле, `Cell(row, "<имя>")`):

| Колонка Excel | Куда попадает |
| --- | --- |
| `DATEPRD` | `date` |
| `NPD_WELL_BORE_CODE` | `npdWellBoreCode` (ключ; строки с пустым ключом пропускаются) |
| `NPD_WELL_BORE_NAME`, `WELL_BORE_CODE` | `name` (первое непустое) |
| `NPD_FIELD_NAME` | `field` |
| `WELL_TYPE` | `type` (мода по строкам скважины) |
| `ON_STREAM_HRS` | `onStreamHrs` |
| `AVG_DOWNHOLE_PRESSURE` | `avgDownholePressure` |
| `AVG_DOWNHOLE_TEMPERATURE` | `avgDownholeTemperature` |
| `AVG_DP_TUBING` | `avgDpTubing` |
| `AVG_ANNULUS_PRESS` | `avgAnnulusPressure` |
| `AVG_CHOKE_SIZE_P` | `avgChokeSize` |
| `AVG_WHP_P` | `avgWhp` |
| `AVG_WHT_P` | `avgWht` |
| `DP_CHOKE_SIZE` | `dpChokeSize` |
| `BORE_OIL_VOL` | `oilVol` |
| `BORE_GAS_VOL` | `gasVol` |
| `BORE_WAT_VOL` | `waterVol` |
| `BORE_WI_VOL` | `waterInjectionVol` |

Дата разбирается тремя способами: `DateTime` из ячейки, Excel-serial (`DateTime.FromOADate` для чисел `1 ≤ x < 100000`) или строка в `InvariantCulture`. Числа — из ячеек `double`/`decimal`/`int`, иначе строка `InvariantCulture`. Пустые и `DBNull` превращаются в `null`. Лист `Monthly Production Data` **не читается**: помесячные суммы считаются на лету из суточных (ADR-016).

**Шаг 2 — регистрация скважин.** По уникальным `NPD_WELL_BORE_CODE` публикуются события `well.registered` в порядке возрастания кода — до любых других событий, чтобы потребители успели завести строки в `wells`.

**Шаг 3 — траектории.** Для каждого ствола ищется файл `*_ACTUAL` в `WellWellbore/**`, у которого имя **родительского каталога** совпадает с именем ствола из Excel после замены `/` → `_` (`NormalizeWellName`). Из файла берутся:

* заголовок: `Bottom Hole MD:` → `tdMd`, `Bottom Hole TVD:` → `tdTvd` (суффикс `m`/`M` отбрасывается);
* таблица после строки `SURVEY LIST`: первые две строки — имена и единицы колонок, данные начинаются с третьей. Колонки: `MD`, `Inc`, `Azim`, `TVD`, `X-Offset`, `Y-Offset`, `UTM E/W`, `UTM N/S`, `DLS`. В событие попадают MD, TVD, зенитный угол, азимут и `UTM E/W` / `UTM N/S` (ED50 / UTM 31N). Строки, где первый столбец не число, пропускаются.

Публикуется одно событие `well.trajectory` на ствол. Если файл не найден или в нём нет секции `SURVEY LIST` — предупреждение в лог, событие не публикуется.

**Шаг 4 — добыча.** Для каждой разобранной строки Excel публикуется `production.daily` в порядке строк файла. Затем `producer.Flush(TimeSpan.FromSeconds(30))` и итоговая запись в лог: сколько строк прочитано, сколько пропущено из-за пустого ключа, сколько событий каждого типа опубликовано.

### 5.3 Координаты устьев

Координаты устьев парсер **не** извлекает: они лежат готовым списком в `sql/seed_well_locations.sql` (7 скважин: коды 5693, 7405, 5351, 5599, 5769, 7078, 7289). Значения получены из заголовков WITSML-выгрузок (`Surface Latitude/Longitude`, `Surface EW/NS`, датум «European 1950 - Mean», зона 31N) и пересчитаны в WGS84 по EPSG:1613 «ED50 to WGS 84 (24)» — тем же преобразованием, что и `CoordinateTransform.Ed50Utm31ToWgs84`. Скрипт идемпотентен (`ON CONFLICT (well_id) DO UPDATE`).

Траектории, наоборот, конвертируются «на лету»: в БД лежат ED50/UTM31N (`well_trajectories.easting/northing`), а `GET /api/wells/{npdWellBoreCode}/trajectory` отдаёт уже WGS84.

## 6. Единицы измерения

| Величина | Единица | Где зафиксирована |
| --- | --- | --- |
| Нефть, вода, газ, закачка (суточные) | м³/сут | комментарии `DailyProduction`, `DailyProductionEntity` |
| Помесячные суммы | м³ | `MonthlyProduction`, `MonthlyProductionDto`, листы отчётов |
| Время работы | часы | `ON_STREAM_HRS`, `on_stream_hrs_sum` |
| Давления (`downhole`, `tubing`, `annulus`, `WHP`) | бар | комментарии моделей |
| Температуры (`downhole`, `WHT`) | °C | комментарии моделей |
| Штуцер (`choke`) | % | комментарии моделей |
| MD, TVD, Easting, Northing | м | `TrajectoryPointDto`, `WellTrajectory` |
| Зенитный угол, азимут | градусы | `TrajectoryPointDto` |
| Широта/долгота | градусы WGS84 | `WellLocationEntity`, `TrajectoryPointDto` |
| Обводнённость, доля в добыче | % | `ReportMetrics.WaterCutPct`, `SharePct` |

## 7. Уточнения по данным

1. **Строки и колонки Excel.** Прогоном ingestion подтверждено 15 634 строки данных (в логе «Прочитано строк: 15634», пустых ключей — 0). Парсер адресует колонки по именам и читает ровно 19 колонок листа `Daily Production Data` (полный перечень — в разделе 5.2); прочие колонки файла (`AVG_CHOKE_UOM`, `FLOW_KIND`, коды месторождения/объекта и т.п.) не используются.
2. **Сопоставление траекторий.** Файл `*_ACTUAL` ищется в `WellWellbore/**`, причём имя **родительского каталога** ствола должно совпасть с `NPD_WELL_BORE_NAME` после замены `/` → `_` (`NormalizeWellName`). Если имя расходится — траектория не загружается, в лог пишется предупреждение, событие `well.trajectory` не публикуется.
3. **Тип скважины (мода `WELL_TYPE`).** Берётся самое частое значение по строкам скважины: `counts.OrderByDescending(pair => pair.Value).First().Key`. При равенстве частот результат не детерминирован — `ThenBy` нет, победитель зависит от порядка перечисления словаря.
4. **Координаты устьев.** Для Volve — статический сид `sql/seed_well_locations.sql` на 7 стволов (коды 5693, 7405, 5351, 5599, 5769, 7078, 7289); автоматического извлечения `Surface Latitude/Longitude` в коде нет. Для SODIR координаты извлекаются из CSV (`wlbNsDecDeg`/`wlbEwDecDeg`), пересчитываются ED50 → WGS84 и пишутся в `sodir_wellbores` и `well_locations` (`source_system = 'sodir'`) — сид не нужен.
5. **Устье и первая точка траектории.** Устье берётся из `well_locations` (сид), первая точка траектории — из WITSML-выгрузки в `well_trajectories`. Это два независимых источника, совпадение в коде не проверяется.
6. **`days_count` в агрегате.** Это `count()` строк `gp.production_daily` (FINAL), а не число суток с `on_stream_hrs > 0`. Строки с нулевыми объёмами увеличивают «дней с данными», но не «дней работы». Поведение осознанное: показатель отражает число суточных записей, попавших в агрегат.

## 8. Данные SODIR

| Хранилище | Что хранит | Ключ |
| --- | --- | --- |
| PostgreSQL `sodir_wellbores` | справочник стволов (development + exploration): имя, оператор, лицензия, поле, статус, TVD/MD, глубина воды, координаты WGS84 | `npd_well_bore_code` (уникальный) |
| PostgreSQL `well_locations` | устья стволов SODIR (WGS84), объединены с Volve (`source_system = 'sodir'`, `external_id = npdidWellbore`) | частичный уникальный `(source_system, external_id)` |
| PostgreSQL `sodir_licences` | справочник лицензий (`licence.csv`) + геометрия активных лицензий `geometry_geojson jsonb` (GeoJSON WGS84, `map_licences.csv`) | `npdid_licence` (уникальный) |
| PostgreSQL `sodir_fields` | справочник месторождений (`field.csv`) + контуры `geometry_geojson jsonb` (GeoJSON WGS84, `map_fields.csv`) | `npdid_field` (уникальный) |
| ClickHouse `gp.field_production_monthly` | помесячная добыча по information carrier: нефть/NGL/конденсат/OE/вода (млн Sm³), газ (млрд Sm³) | `(npd_information_carrier, year, month)` |
| Qdrant `geopulse_docs` | чанки описаний месторождений из `field_description.csv` и текстовых отчётов Volve (`--source reports`), вектор 1024d (`bge-m3`) | `source_ref` в payload, PointId = UUID от `source_ref` |

Маппинг колонок (фактические заголовки CSV):

| Назначение | wellbore_* | field_production_monthly | field_description |
| --- | --- | --- | --- |
| NPD-код | `wlbNpdidWellbore` | `prfNpdidInformationCarrier` | `fldNpdidField` |
| Имя | `wlbWellboreName` / `wlbWell` | `prfInformationCarrier` | `fldName` |
| Поле / оператор | `wlbField` / `wlbDrillingOperator` | — | — |
| Глубины | `wlbFinalVerticalDepth` (TVD), `wlbTotalDepth` (MD) | — | — |
| Координаты (ED50 → WGS84) | `wlbNsDecDeg`, `wlbEwDecDeg` | — | — |
| Объёмы | — | `prfPrdOilNetMillSm3`, `prfPrdGasNetBillSm3`, `prfPrdNGLNetMillSm3`, `prfPrdCondensateNetMillSm3`, `prfPrdOeNetMillSm3`, `prfPrdProducedWaterInFieldMillSm3` | — |
| Текст | — | — | `fldDescriptionHeading`, `fldDescriptionText` |

Геометрии (`map_licences.csv`, `map_fields.csv`): CRS — ED50 geographic (`prlAreaCurrent.prj` / `fldArea.prj`), WKT-колонки `prlAreaGeometryWKT` / `fldAreaGeometryWKT`, ключи `prlNpdidLicence` / `fldNpdidField`. Активность лицензии — `prlStatus == "ACTIVE"`. API отдаёт слои как GeoJSON `FeatureCollection` (WGS84): `GET /api/sodir/licences`, `GET /api/sodir/fields`, `GET /api/sodir/wellbores`.

Последняя сверка с кодом: 2026-12-22
