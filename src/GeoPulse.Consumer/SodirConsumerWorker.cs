using Confluent.Kafka;
using GeoPulse.Core.Events;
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
                    var classification = SodirEventClassifier.Classify(result.Message.Value);

                    switch (classification.Kind)
                    {
                        case SodirMessageKind.Wellbore:
                            {
                                await UpsertWellboreAsync(db, classification.Wellbore!);
                                counters.Wellbores++;
                                consumer.Commit(result);
                                break;
                            }

                        case SodirMessageKind.FieldProductionMonthly:
                        case SodirMessageKind.FieldDescription:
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
                    "SodirConsumer завершён: получено {Received}, стволов {Wellbores}, в DLQ {Dlq}",
                    counters.Received, counters.Wellbores, counters.ToDlq);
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

        private static NpgsqlParameter Text(string name, string? value) =>
            new(name, NpgsqlDbType.Text) { Value = (object?)value ?? DBNull.Value };

        private static NpgsqlParameter Double(string name, double? value) =>
            new(name, NpgsqlDbType.Double) { Value = (object?)value ?? DBNull.Value };

        private static NpgsqlParameter Date(string name, DateOnly? value) =>
            new(name, NpgsqlDbType.Date) { Value = (object?)value ?? DBNull.Value };

        private sealed class Counters
        {
            public long Received;
            public long Wellbores;
            public long ToDlq;
        }
    }
}
