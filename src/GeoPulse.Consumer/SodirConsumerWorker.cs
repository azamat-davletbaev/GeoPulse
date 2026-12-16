using System.Globalization;
using Confluent.Kafka;
using GeoPulse.Core.Events;
using GeoPulse.Core.Models;
using GeoPulse.Infrastructure;
using GeoPulse.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace GeoPulse.Consumer
{
    /// <summary>
    /// Читатель отдельного топика SODIR (sodir-ingest) внутри того же процесса, что и
    /// Volve-консьюмер. Пишет справочник стволов в PostgreSQL (<c>sodir_wellbores</c>);
    /// события помесячной добычи и описаний пропускает — ими занимается CHIngest.
    /// Отдельная consumer-группа гарантирует, что Volve-поток не видит SODIR-события.
    /// </summary>
    public sealed class SodirConsumerWorker : BackgroundService
    {
        private const string ConsumerGroup = "geopulse-sodir-consumer";
        private const int ConsumeErrorDelayMs = 1_000;

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IConfiguration _configuration;
        private readonly ILogger<SodirConsumerWorker> _logger;
        private readonly DlqPublisher _dlq;
        private readonly TopicProvisioner _topics;

        /// <summary>Конструктор.</summary>
        public SodirConsumerWorker(
            IServiceScopeFactory scopeFactory,
            IConfiguration configuration,
            ILogger<SodirConsumerWorker> logger,
            DlqPublisher dlq,
            TopicProvisioner topics)
        {
            _scopeFactory = scopeFactory;
            _configuration = configuration;
            _logger = logger;
            _dlq = dlq;
            _topics = topics;
        }

        /// <inheritdoc />
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();

            // Миграции применяет Volve-консьюмер (ProductionConsumerService) в этом же процессе.
            // Конкурентный MigrateAsync из двух hosted services небезопасен, поэтому здесь
            // только ждём появления таблицы sodir_wellbores.
            await WaitForSchemaAsync(db, stoppingToken);

            var bootstrapServers = _configuration["Kafka:BootstrapServers"]
                ?? throw new InvalidOperationException("Не задан Kafka:BootstrapServers в appsettings.json.");
            var topic = _configuration["Kafka:SodirTopic"] ?? "sodir-ingest";
            var dlqTopic = _configuration["Kafka:SodirDlqTopic"] ?? "sodir-ingest-dlq";

            var partitions = _configuration.GetValue("Kafka:TopicPartitions", 1);
            var replicationFactor = _configuration.GetValue("Kafka:ReplicationFactor", 1);
            await _topics.EnsureAsync(
                bootstrapServers,
                topic,
                partitions <= 0 ? 1 : partitions,
                (short)(replicationFactor <= 0 ? 1 : replicationFactor),
                stoppingToken);

            var consumerConfig = new ConsumerConfig
            {
                BootstrapServers = bootstrapServers,
                GroupId = ConsumerGroup,
                AutoOffsetReset = AutoOffsetReset.Earliest,
                EnableAutoCommit = false,
                AllowAutoCreateTopics = true
            };

            using var consumer = new ConsumerBuilder<string, string>(consumerConfig).Build();
            consumer.Subscribe(topic);

            var counters = new Counters();
            _logger.LogInformation("SodirConsumer запущен: топик {Topic}, группа {Group}", topic, ConsumerGroup);

            try
            {
                while (!stoppingToken.IsCancellationRequested)
                {
                    ConsumeResult<string, string>? result;
                    try
                    {
                        result = consumer.Consume(TimeSpan.FromMilliseconds(250));
                    }
                    catch (ConsumeException ex)
                    {
                        _logger.LogWarning(
                            "Ошибка чтения из топика {Topic}: {Reason}. Повтор через {DelayMs} мс",
                            topic, ex.Error.Reason, ConsumeErrorDelayMs);

                        try
                        {
                            await Task.Delay(ConsumeErrorDelayMs, stoppingToken);
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }

                        continue;
                    }

                    if (result is null)
                    {
                        continue;
                    }

                    counters.Received++;

                    // Спан обработки сообщения: родитель — контекст из заголовков Kafka.
                    using var activity = KafkaTelemetry.StartConsumerActivity(
                        topic, result.Message.Headers, result.Message.Key);

                    var classification = SodirEventClassifier.Classify(result.Message.Value);

                    switch (classification.Kind)
                    {
                        case SodirMessageKind.Wellbore:
                            {
                                await UpsertWellboreAsync(db, classification.Wellbore!);
                                await UpsertWellLocationAsync(db, classification.Wellbore!);
                                counters.Wellbores++;
                                consumer.Commit(result);
                                break;
                            }

                        case SodirMessageKind.Field:
                            {
                                await UpsertFieldAsync(db, classification.Field!);
                                counters.Fields++;
                                consumer.Commit(result);
                                break;
                            }

                        case SodirMessageKind.Licence:
                            {
                                await UpsertLicenceAsync(db, classification.Licence!);
                                counters.Licences++;
                                consumer.Commit(result);
                                break;
                            }

                        case SodirMessageKind.WellboreFormationTop:
                            {
                                await UpsertFormationTopAsync(db, classification.FormationTop!);
                                counters.FormationTops++;
                                consumer.Commit(result);
                                break;
                            }

                        case SodirMessageKind.LicencePolygon:
                            {
                                await UpsertLicencePolygonAsync(db, classification.LicencePolygon!);
                                counters.LicencePolygons++;
                                consumer.Commit(result);
                                break;
                            }

                        case SodirMessageKind.FieldPolygon:
                            {
                                await UpsertFieldPolygonAsync(db, classification.FieldPolygon!);
                                counters.FieldPolygons++;
                                consumer.Commit(result);
                                break;
                            }

                        case SodirMessageKind.FieldProductionMonthly:
                        case SodirMessageKind.FieldDescription:
                        case SodirMessageKind.ReportDocument:
                            {
                                // Пишется в ClickHouse/Qdrant силами CHIngest — здесь только подтверждаем.
                                consumer.Commit(result);
                                break;
                            }

                        default:
                            {
                                await _dlq.PublishAsync(
                                    dlqTopic, result, classification.Error ?? DlqReasons.InvalidEvent, stoppingToken);
                                counters.ToDlq++;
                                consumer.Commit(result);
                                break;
                            }
                    }
                }
            }
            finally
            {
                try
                {
                    consumer.Close();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Ошибка при закрытии SodirConsumer");
                }

                _dlq.Flush(TimeSpan.FromSeconds(10));

                _logger.LogInformation(
                    "SodirConsumer завершён: получено {Received}, стволов {Wellbores}, месторождений {Fields}, лицензий {Licences}, горизонтов {FormationTops}, геометрий лицензий {LicencePolygons}, контуров {FieldPolygons}, в DLQ {Dlq}",
                    counters.Received, counters.Wellbores, counters.Fields, counters.Licences, counters.FormationTops, counters.LicencePolygons, counters.FieldPolygons, counters.ToDlq);
            }
        }

        /// <summary>
        /// Ждёт, пока миграции (выполняемые Volve-консьюмером) создадут таблицу <c>sodir_wellbores</c>.
        /// Пока таблицы нет, PostgreSQL возвращает 42P01 (undefined_table) — повторяем с паузой.
        /// </summary>
        private async Task WaitForSchemaAsync(CoreDbContext db, CancellationToken cancellationToken)
        {
            for (var attempt = 0; attempt < 120; attempt++)
            {
                try
                {
                    // Таблица существует — выходим (пустая она или нет, неважно).
                    await db.SodirWellbores.AnyAsync(cancellationToken);
                    return;
                }
                catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UndefinedTable)
                {
                    try
                    {
                        await Task.Delay(1_000, cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                }
            }

            _logger.LogError("Таблица sodir_wellbores не создана миграциями за отведённое время");
        }

        /// <summary>Апсерт ствола по уникальному ключу npd_well_bore_code.</summary>
        private static async Task UpsertWellboreAsync(CoreDbContext db, SodirWellboreData wellbore)
        {
            const string sql =
                "INSERT INTO sodir_wellbores (" +
                "npd_well_bore_code, wellbore_name, well_name, operator, production_licence, status, purpose, content, " +
                "well_type, category, field, discovery, entry_date, completion_date, kelly_bush_elevation, water_depth, " +
                "kick_off_point, final_vertical_depth, total_depth, geodetic_datum, latitude, longitude, main_area, drilling_facility) VALUES (" +
                "@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9,@p10,@p11,@p12,@p13,@p14,@p15,@p16,@p17,@p18,@p19,@p20,@p21,@p22,@p23) " +
                "ON CONFLICT (npd_well_bore_code) DO UPDATE SET " +
                "wellbore_name = EXCLUDED.wellbore_name, well_name = EXCLUDED.well_name, operator = EXCLUDED.operator, " +
                "production_licence = EXCLUDED.production_licence, status = EXCLUDED.status, purpose = EXCLUDED.purpose, " +
                "content = EXCLUDED.content, well_type = EXCLUDED.well_type, category = EXCLUDED.category, field = EXCLUDED.field, " +
                "discovery = EXCLUDED.discovery, entry_date = EXCLUDED.entry_date, completion_date = EXCLUDED.completion_date, " +
                "kelly_bush_elevation = EXCLUDED.kelly_bush_elevation, water_depth = EXCLUDED.water_depth, " +
                "kick_off_point = EXCLUDED.kick_off_point, final_vertical_depth = EXCLUDED.final_vertical_depth, " +
                "total_depth = EXCLUDED.total_depth, geodetic_datum = EXCLUDED.geodetic_datum, latitude = EXCLUDED.latitude, " +
                "longitude = EXCLUDED.longitude, main_area = EXCLUDED.main_area, drilling_facility = EXCLUDED.drilling_facility";

            await db.Database.ExecuteSqlRawAsync(sql,
                new NpgsqlParameter("@p0", NpgsqlDbType.Integer) { Value = wellbore.NpdidWellbore },
                Text("@p1", wellbore.WellboreName),
                Text("@p2", wellbore.WellName),
                Text("@p3", wellbore.Operator),
                Text("@p4", wellbore.ProductionLicence),
                Text("@p5", wellbore.Status),
                Text("@p6", wellbore.Purpose),
                Text("@p7", wellbore.Content),
                Text("@p8", wellbore.WellType),
                Text("@p9", wellbore.Category),
                Text("@p10", wellbore.Field),
                Text("@p11", wellbore.Discovery),
                Date("@p12", wellbore.EntryDate),
                Date("@p13", wellbore.CompletionDate),
                Double("@p14", wellbore.KellyBushElevation),
                Double("@p15", wellbore.WaterDepth),
                Double("@p16", wellbore.KickOffPoint),
                Double("@p17", wellbore.FinalVerticalDepth),
                Double("@p18", wellbore.TotalDepth),
                Text("@p19", wellbore.GeodeticDatum),
                Double("@p20", wellbore.Latitude),
                Double("@p21", wellbore.Longitude),
                Text("@p22", wellbore.MainArea),
                Text("@p23", wellbore.DrillingFacility));
        }

        /// <summary>
        /// Апсерт устья ствола SODIR в объединённую таблицу well_locations (source_system = 'sodir').
        /// Координаты ED50 → WGS84 округляются до 7 знаков; при пустых или невалидных координатах
        /// запись пропускается без ошибки и без DLQ.
        /// </summary>
        private static async Task UpsertWellLocationAsync(CoreDbContext db, SodirWellboreData wellbore)
        {
            if (!SodirWellLocation.TryConvertToWgs84(
                wellbore.NsDecDeg, wellbore.EwDecDeg, out var latitude, out var longitude))
            {
                return;
            }

            const string sql =
                "INSERT INTO well_locations (" +
                "source_system, external_id, well_name, field_name, well_purpose, latitude, longitude, source) " +
                "VALUES (@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7) " +
                "ON CONFLICT (source_system, external_id) WHERE external_id IS NOT NULL DO UPDATE SET " +
                "well_name = EXCLUDED.well_name, field_name = EXCLUDED.field_name, well_purpose = EXCLUDED.well_purpose, " +
                "latitude = EXCLUDED.latitude, longitude = EXCLUDED.longitude, source = EXCLUDED.source";

            var wellName = string.IsNullOrWhiteSpace(wellbore.WellboreName) ? null : wellbore.WellboreName;

            await db.Database.ExecuteSqlRawAsync(sql,
                Text("@p0", WellLocationSourceSystems.Sodir),
                Text("@p1", wellbore.NpdidWellbore.ToString(CultureInfo.InvariantCulture)),
                Text("@p2", wellName),
                Text("@p3", wellbore.Field),
                Text("@p4", wellbore.Purpose ?? wellbore.WellType),
                Double("@p5", latitude),
                Double("@p6", longitude),
                Text("@p7", "sodir.wellbore (ED50 -> WGS84)"));
        }

        /// <summary>Апсерт месторождения по уникальному ключу npdid_field.</summary>
        private static async Task UpsertFieldAsync(CoreDbContext db, SodirFieldData field)
        {
            const string sql =
                "INSERT INTO sodir_fields (" +
                "npdid_field, field_name, company_long_name, current_activity_status, discovery_wellbore_name, " +
                "discovery_wellbore_completion_date, main_area, owner_kind, owner_name, main_supply_base, hc_type, " +
                "npdid_owner, npdid_wellbore, npdid_company, fact_page_url, fact_map_url, date_updated, date_updated_max, date_sync_npd) VALUES (" +
                "@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9,@p10,@p11,@p12,@p13,@p14,@p15,@p16,@p17,@p18) " +
                "ON CONFLICT (npdid_field) DO UPDATE SET " +
                "field_name = EXCLUDED.field_name, company_long_name = EXCLUDED.company_long_name, " +
                "current_activity_status = EXCLUDED.current_activity_status, discovery_wellbore_name = EXCLUDED.discovery_wellbore_name, " +
                "discovery_wellbore_completion_date = EXCLUDED.discovery_wellbore_completion_date, main_area = EXCLUDED.main_area, " +
                "owner_kind = EXCLUDED.owner_kind, owner_name = EXCLUDED.owner_name, main_supply_base = EXCLUDED.main_supply_base, " +
                "hc_type = EXCLUDED.hc_type, npdid_owner = EXCLUDED.npdid_owner, npdid_wellbore = EXCLUDED.npdid_wellbore, " +
                "npdid_company = EXCLUDED.npdid_company, fact_page_url = EXCLUDED.fact_page_url, fact_map_url = EXCLUDED.fact_map_url, " +
                "date_updated = EXCLUDED.date_updated, date_updated_max = EXCLUDED.date_updated_max, date_sync_npd = EXCLUDED.date_sync_npd";

            await db.Database.ExecuteSqlRawAsync(sql,
                new NpgsqlParameter("@p0", NpgsqlDbType.Integer) { Value = field.NpdidField },
                Text("@p1", field.FieldName),
                Text("@p2", field.CompanyLongName),
                Text("@p3", field.CurrentActivityStatus),
                Text("@p4", field.DiscoveryWellboreName),
                Date("@p5", field.DiscoveryWellboreCompletionDate),
                Text("@p6", field.MainArea),
                Text("@p7", field.OwnerKind),
                Text("@p8", field.OwnerName),
                Text("@p9", field.MainSupplyBase),
                Text("@p10", field.HcType),
                Int("@p11", field.NpdidOwner),
                Int("@p12", field.NpdidWellbore),
                Int("@p13", field.NpdidCompany),
                Text("@p14", field.FactPageUrl),
                Text("@p15", field.FactMapUrl),
                Date("@p16", field.DateUpdated),
                Date("@p17", field.DateUpdatedMax),
                Date("@p18", field.DateSyncNpd));
        }

        /// <summary>Апсерт лицензии по уникальному ключу npdid_licence.</summary>
        private static async Task UpsertLicenceAsync(CoreDbContext db, SodirLicenceData licence)
        {
            const string sql =
                "INSERT INTO sodir_licences (" +
                "npdid_licence, name, licensing_activity_name, main_area, status, stratigraphical, date_granted, date_valid_to, " +
                "original_area, current_area, phase_current, partition_from, npdid_partition_from, addit_area_to, " +
                "npdid_addit_area_to, fact_page_url, fact_map_url, date_updated, date_updated_max, date_sync_npd) VALUES (" +
                "@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9,@p10,@p11,@p12,@p13,@p14,@p15,@p16,@p17,@p18,@p19) " +
                "ON CONFLICT (npdid_licence) DO UPDATE SET " +
                "name = EXCLUDED.name, licensing_activity_name = EXCLUDED.licensing_activity_name, main_area = EXCLUDED.main_area, " +
                "status = EXCLUDED.status, stratigraphical = EXCLUDED.stratigraphical, date_granted = EXCLUDED.date_granted, " +
                "date_valid_to = EXCLUDED.date_valid_to, original_area = EXCLUDED.original_area, current_area = EXCLUDED.current_area, " +
                "phase_current = EXCLUDED.phase_current, partition_from = EXCLUDED.partition_from, " +
                "npdid_partition_from = EXCLUDED.npdid_partition_from, addit_area_to = EXCLUDED.addit_area_to, " +
                "npdid_addit_area_to = EXCLUDED.npdid_addit_area_to, fact_page_url = EXCLUDED.fact_page_url, " +
                "fact_map_url = EXCLUDED.fact_map_url, date_updated = EXCLUDED.date_updated, " +
                "date_updated_max = EXCLUDED.date_updated_max, date_sync_npd = EXCLUDED.date_sync_npd";

            await db.Database.ExecuteSqlRawAsync(sql,
                new NpgsqlParameter("@p0", NpgsqlDbType.Integer) { Value = licence.NpdidLicence },
                Text("@p1", licence.Name),
                Text("@p2", licence.LicensingActivityName),
                Text("@p3", licence.MainArea),
                Text("@p4", licence.Status),
                Text("@p5", licence.Stratigraphical),
                Date("@p6", licence.DateGranted),
                Date("@p7", licence.DateValidTo),
                Double("@p8", licence.OriginalArea),
                Double("@p9", licence.CurrentArea),
                Text("@p10", licence.PhaseCurrent),
                Text("@p11", licence.PartitionFrom),
                Int("@p12", licence.NpdidPartitionFrom),
                Text("@p13", licence.AdditAreaTo),
                Int("@p14", licence.NpdidAdditAreaTo),
                Text("@p15", licence.FactPageUrl),
                Text("@p16", licence.FactMapUrl),
                Date("@p17", licence.DateUpdated),
                Date("@p18", licence.DateUpdatedMax),
                Date("@p19", licence.DateSyncNpd));
        }

        /// <summary>
        /// Апсерт геометрии лицензии. При конфликте обновляется только geometry_geojson —
        /// табличные поля (из sodir.licence) не перезатираются; name/status в INSERT
        /// заполняются из события геометрии, чтобы удовлетворить NOT NULL при первом вставлении.
        /// </summary>
        private static async Task UpsertLicencePolygonAsync(CoreDbContext db, SodirLicencePolygonData licence)
        {
            const string sql =
                "INSERT INTO sodir_licences (npdid_licence, name, status, geometry_geojson) VALUES (@p0,@p1,@p2,@p3) " +
                "ON CONFLICT (npdid_licence) DO UPDATE SET geometry_geojson = EXCLUDED.geometry_geojson";

            await db.Database.ExecuteSqlRawAsync(sql,
                new NpgsqlParameter("@p0", NpgsqlDbType.Integer) { Value = licence.NpdidLicence },
                Text("@p1", licence.Name),
                Text("@p2", licence.Status),
                Jsonb("@p3", licence.GeometryGeoJson));
        }

        /// <summary>
        /// Апсерт контура месторождения. При конфликте обновляется только geometry_geojson —
        /// табличные поля (из sodir.field) не перезатираются.
        /// </summary>
        private static async Task UpsertFieldPolygonAsync(CoreDbContext db, SodirFieldPolygonData field)
        {
            const string sql =
                "INSERT INTO sodir_fields (npdid_field, field_name, current_activity_status, geometry_geojson) " +
                "VALUES (@p0,@p1,@p2,@p3) " +
                "ON CONFLICT (npdid_field) DO UPDATE SET geometry_geojson = EXCLUDED.geometry_geojson";

            await db.Database.ExecuteSqlRawAsync(sql,
                new NpgsqlParameter("@p0", NpgsqlDbType.Integer) { Value = field.NpdidField },
                Text("@p1", field.FieldName),
                Text("@p2", field.CurrentActivityStatus),
                Jsonb("@p3", field.GeometryGeoJson));
        }

        /// <summary>Апсерт горизонта по композитному ключу (ствол, кровля, подошва, имя).</summary>
        private static async Task UpsertFormationTopAsync(CoreDbContext db, SodirWellboreFormationTopData top)
        {
            const string sql =
                "INSERT INTO sodir_wellbore_formation_tops (" +
                "npd_well_bore_code, wellbore_name, top_depth, bottom_depth, name, level, parent_name, " +
                "npdid_litho_strat, npdid_litho_strat_parent, wellbore_updated_date, date_sync_npd) VALUES (" +
                "@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9,@p10) " +
                "ON CONFLICT (npd_well_bore_code, top_depth, bottom_depth, name) DO UPDATE SET " +
                "wellbore_name = EXCLUDED.wellbore_name, level = EXCLUDED.level, parent_name = EXCLUDED.parent_name, " +
                "npdid_litho_strat = EXCLUDED.npdid_litho_strat, npdid_litho_strat_parent = EXCLUDED.npdid_litho_strat_parent, " +
                "wellbore_updated_date = EXCLUDED.wellbore_updated_date, date_sync_npd = EXCLUDED.date_sync_npd";

            await db.Database.ExecuteSqlRawAsync(sql,
                new NpgsqlParameter("@p0", NpgsqlDbType.Integer) { Value = top.NpdWellBoreCode },
                Text("@p1", top.WellboreName),
                Double("@p2", top.TopDepth),
                Double("@p3", top.BottomDepth),
                Text("@p4", top.UnitName),
                Text("@p5", top.UnitLevel),
                Text("@p6", top.ParentUnitName),
                Int("@p7", top.NpdidLithoStrat),
                Int("@p8", top.NpdidLithoStratParent),
                Date("@p9", top.WellboreUpdatedDate),
                Date("@p10", top.DateSyncNpd));
        }

        private static NpgsqlParameter Text(string name, string? value) =>
            new(name, NpgsqlDbType.Text) { Value = (object?)value ?? DBNull.Value };

        private static NpgsqlParameter Double(string name, double? value) =>
            new(name, NpgsqlDbType.Double) { Value = (object?)value ?? DBNull.Value };

        private static NpgsqlParameter Date(string name, DateOnly? value) =>
            new(name, NpgsqlDbType.Date) { Value = (object?)value ?? DBNull.Value };

        private static NpgsqlParameter Int(string name, int? value) =>
            new(name, NpgsqlDbType.Integer) { Value = (object?)value ?? DBNull.Value };

        private static NpgsqlParameter Jsonb(string name, string? value) =>
            new(name, NpgsqlDbType.Jsonb) { Value = (object?)value ?? DBNull.Value };

        private sealed class Counters
        {
            public long Received;
            public long Wellbores;
            public long Fields;
            public long Licences;
            public long FormationTops;
            public long LicencePolygons;
            public long FieldPolygons;
            public long ToDlq;
        }
    }
}
