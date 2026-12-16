using System.Globalization;
using System.Text;
using ClickHouse.Client.ADO;
using Confluent.Kafka;
using GeoPulse.AI;
using GeoPulse.ClickHouse;
using GeoPulse.Core.Events;
using GeoPulse.Messaging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GeoPulse.CHIngest
{
    /// <summary>
    /// Читатель топика SODIR (sodir-ingest) внутри процесса CHIngest. Пишет помесячную
    /// добычу в ClickHouse (<c>gp.field_production_monthly</c>) и индексирует описания
    /// месторождений в Qdrant (эмбеддинги через IEmbeddingGenerator). Справочник стволов
    /// в PostgreSQL пишет SodirConsumer — здесь эти события только подтверждаются.
    /// </summary>
    public sealed class SodirCHIngestWorker : BackgroundService
    {
        private const string ConsumerGroup = "geopulse-sodir-chingest";
        private const int ConsumeErrorDelayMs = 1_000;

        private static readonly string[] SchemaStatements =
        {
            ClickHouseSchema.CreateDatabaseSql,
            ClickHouseSchema.CreateFieldProductionMonthlySql
        };

        private readonly IConfiguration _configuration;
        private readonly ILogger<SodirCHIngestWorker> _logger;
        private readonly DlqPublisher _dlq;
        private readonly TopicProvisioner _topics;
        private readonly DocumentIndexer _indexer;

        /// <summary>Конструктор.</summary>
        public SodirCHIngestWorker(
            IConfiguration configuration,
            ILogger<SodirCHIngestWorker> logger,
            DlqPublisher dlq,
            TopicProvisioner topics,
            DocumentIndexer indexer)
        {
            _configuration = configuration;
            _logger = logger;
            _dlq = dlq;
            _topics = topics;
            _indexer = indexer;
        }

        /// <inheritdoc />
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var clickHouseConnectionString = _configuration["ClickHouse:ConnectionString"]
                ?? throw new InvalidOperationException("Не задан ClickHouse:ConnectionString в appsettings.json.");
            var bootstrapServers = _configuration["Kafka:BootstrapServers"]
                ?? throw new InvalidOperationException("Не задан Kafka:BootstrapServers в appsettings.json.");
            var topic = _configuration["Kafka:SodirTopic"] ?? "sodir-ingest";
            var dlqTopic = _configuration["Kafka:SodirDlqTopic"] ?? "sodir-ingest-dlq";
            var batchSize = _configuration.GetValue("Kafka:BatchSize", 500);
            if (batchSize <= 0)
            {
                batchSize = 500;
            }

            await ClickHouseSchema.EnsureAsync(clickHouseConnectionString, SchemaStatements, stoppingToken);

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

            var session = new Session
            {
                ConnectionString = clickHouseConnectionString,
                DlqTopic = dlqTopic,
                BatchSize = batchSize,
                Consumer = consumer,
                Counters = new Counters()
            };

            _logger.LogInformation("SodirCHIngest запущен: топик {Topic}, группа {Group}", topic, ConsumerGroup);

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
                        await FlushAsync(session, stoppingToken);
                        continue;
                    }

                    session.Counters.Received++;

                    // Спан обработки сообщения: родитель — контекст из заголовков Kafka.
                    using var activity = KafkaTelemetry.StartConsumerActivity(
                        topic, result.Message.Headers, result.Message.Key);

                    var classification = SodirEventClassifier.Classify(result.Message.Value);
                    await HandleAsync(session, classification, result, stoppingToken);
                }
            }
            finally
            {
                await FlushAsync(session, stoppingToken);

                try
                {
                    consumer.Close();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Ошибка при закрытии SodirCHIngest");
                }

                _dlq.Flush(TimeSpan.FromSeconds(10));

                _logger.LogInformation(
                    "SodirCHIngest завершён: получено {Received}, помесячных строк {Monthly}, проиндексировано {Indexed}, в DLQ {Dlq}",
                    session.Counters.Received, session.Counters.Monthly, session.Counters.Indexed, session.Counters.ToDlq);
            }
        }

        private async Task HandleAsync(
            Session session,
            SodirClassifiedEvent classification,
            ConsumeResult<string, string> result,
            CancellationToken cancellationToken)
        {
            switch (classification.Kind)
            {
                case SodirMessageKind.Wellbore:
                case SodirMessageKind.Field:
                case SodirMessageKind.Licence:
                case SodirMessageKind.WellboreFormationTop:
                case SodirMessageKind.LicencePolygon:
                case SodirMessageKind.FieldPolygon:
                    {
                        // Справочники (стволы/месторождения/лицензии/горизонты) и их геометрии
                        // пишет SodirConsumer в PostgreSQL — здесь только подтверждаем.
                        await FlushAsync(session, cancellationToken);
                        session.Consumer.Commit(result);
                        break;
                    }

                case SodirMessageKind.FieldProductionMonthly:
                    {
                        session.Batch.Add(ToRow(classification.FieldProductionMonthly!));
                        if (session.Batch.Count >= session.BatchSize)
                        {
                            await FlushAsync(session, cancellationToken);
                        }

                        break;
                    }

                case SodirMessageKind.FieldDescription:
                    {
                        await FlushAsync(session, cancellationToken);

                        try
                        {
                            var indexed = await _indexer.IndexFieldDescriptionAsync(
                                classification.FieldDescription!, cancellationToken);
                            session.Counters.Indexed += indexed;
                        }
                        catch (Exception ex)
                        {
                            // Qdrant/Ollama могут быть недоступны (например, профиль local-ai не запущен).
                            // Не блокируем конвейер: повторный запуск импорта переиндексирует идемпотентно.
                            _logger.LogError(
                                ex,
                                "Qdrant: не удалось проиндексировать описание поля {Field}/{Heading}",
                                classification.FieldDescription?.FieldName,
                                classification.FieldDescription?.Heading);
                        }

                        session.Consumer.Commit(result);
                        break;
                    }

                case SodirMessageKind.ReportDocument:
                    {
                        await FlushAsync(session, cancellationToken);

                        try
                        {
                            var indexed = await _indexer.IndexReportDocumentAsync(
                                classification.ReportDocument!, cancellationToken);
                            session.Counters.Indexed += indexed;
                        }
                        catch (Exception ex)
                        {
                            // Qdrant/эмбеддер могут быть недоступны — не блокируем конвейер:
                            // повторный импорт переиндексирует идемпотентно (детерминированный PointId).
                            _logger.LogError(
                                ex,
                                "Qdrant: не удалось проиндексировать чанк отчёта {SourceRef}",
                                classification.ReportDocument?.SourceRef);
                        }

                        session.Consumer.Commit(result);
                        break;
                    }

                default:
                    {
                        await FlushAsync(session, cancellationToken);
                        await _dlq.PublishAsync(
                            session.DlqTopic, result, classification.Error ?? DlqReasons.InvalidEvent, cancellationToken);
                        session.Counters.ToDlq++;
                        session.Consumer.Commit(result);
                        break;
                    }
            }
        }

        private async Task FlushAsync(Session session, CancellationToken cancellationToken)
        {
            if (session.Batch.Count == 0)
            {
                return;
            }

            await InsertBatchAsync(session.ConnectionString, session.Batch, cancellationToken);
            session.Counters.Monthly += session.Batch.Count;
            session.Batch.Clear();

            session.Consumer.Commit();

            _logger.LogInformation("SodirCHIngest: помесячных строк записано {Monthly}", session.Counters.Monthly);
        }

        private static async Task InsertBatchAsync(
            string connectionString,
            IReadOnlyList<MonthlyRow> batch,
            CancellationToken cancellationToken)
        {
            await using var connection = new ClickHouseConnection(connectionString);
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();

            var sql = new StringBuilder(batch.Count * 160 + 256);
            sql.Append("INSERT INTO gp.field_production_monthly " +
                       "(npd_information_carrier, carrier_name, year, month, oil_net_mill_sm3, gas_net_bill_sm3, " +
                       "ngl_net_mill_sm3, condensate_net_mill_sm3, oe_net_mill_sm3, produced_water_mill_sm3) VALUES ");

            for (var i = 0; i < batch.Count; i++)
            {
                if (i > 0)
                {
                    sql.Append(',');
                }

                var row = batch[i];
                sql.Append('(');
                sql.Append(row.NpdInformationCarrier.ToString(CultureInfo.InvariantCulture)).Append(", ");
                sql.Append(EscapeString(row.CarrierName)).Append(", ");
                sql.Append(row.Year.ToString(CultureInfo.InvariantCulture)).Append(", ");
                sql.Append(row.Month.ToString(CultureInfo.InvariantCulture)).Append(", ");
                sql.Append(Float(row.OilNetMillSm3)).Append(", ");
                sql.Append(Float(row.GasNetBillSm3)).Append(", ");
                sql.Append(Float(row.NglNetMillSm3)).Append(", ");
                sql.Append(Float(row.CondensateNetMillSm3)).Append(", ");
                sql.Append(Float(row.OeNetMillSm3)).Append(", ");
                sql.Append(Float(row.ProducedWaterMillSm3));
                sql.Append(')');
            }

            command.CommandText = sql.ToString();
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        private static MonthlyRow ToRow(SodirFieldProductionMonthlyData data) => new()
        {
            NpdInformationCarrier = (uint)data.NpdidInformationCarrier,
            CarrierName = data.CarrierName,
            Year = (ushort)data.Year,
            Month = (byte)data.Month,
            OilNetMillSm3 = data.OilNetMillSm3,
            GasNetBillSm3 = data.GasNetBillSm3,
            NglNetMillSm3 = data.NglNetMillSm3,
            CondensateNetMillSm3 = data.CondensateNetMillSm3,
            OeNetMillSm3 = data.OeNetMillSm3,
            ProducedWaterMillSm3 = data.ProducedWaterMillSm3
        };

        /// <summary>Форматирует nullable double как литерал Float64 (null → 0), как в CHIngestService.</summary>
        private static string Float(double? value) =>
            value?.ToString("R", CultureInfo.InvariantCulture) ?? "0";

        private static string EscapeString(string value) =>
            "'" + value.Replace("'", "''") + "'";

        private sealed class Session
        {
            public required string ConnectionString { get; init; }
            public required string DlqTopic { get; init; }
            public required int BatchSize { get; init; }
            public required IConsumer<string, string> Consumer { get; init; }
            public required Counters Counters { get; init; }
            public List<MonthlyRow> Batch { get; } = new();
        }

        private sealed class Counters
        {
            public long Received;
            public long Monthly;
            public long Indexed;
            public long ToDlq;
        }

        private sealed class MonthlyRow
        {
            public uint NpdInformationCarrier { get; init; }
            public string CarrierName { get; init; } = string.Empty;
            public ushort Year { get; init; }
            public byte Month { get; init; }
            public double? OilNetMillSm3 { get; init; }
            public double? GasNetBillSm3 { get; init; }
            public double? NglNetMillSm3 { get; init; }
            public double? CondensateNetMillSm3 { get; init; }
            public double? OeNetMillSm3 { get; init; }
            public double? ProducedWaterMillSm3 { get; init; }
        }
    }
}
