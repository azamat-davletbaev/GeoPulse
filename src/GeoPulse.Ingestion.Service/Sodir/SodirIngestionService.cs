using System.Globalization;
using System.Text.Json;
using Confluent.Kafka;
using GeoPulse.Core.Events;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace GeoPulse.Ingestion.Service.Sodir
{
    /// <summary>
    /// Одноразовый импортёр CSV SODIR: читает четыре файла из data/sodir/, пересчитывает
    /// координаты ED50 → WGS84 и публикует события sodir.* в отдельный топик sodir-ingest.
    /// Контур Volve (production-daily) не затрагивается.
    /// </summary>
    public sealed class SodirIngestionService
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<SodirIngestionService> _logger;

        /// <summary>Конструктор.</summary>
        public SodirIngestionService(IConfiguration configuration, ILogger<SodirIngestionService> logger)
        {
            _configuration = configuration;
            _logger = logger;
        }

        /// <summary>Запускает импорт всех четырёх датасетов.</summary>
        public Task RunAsync(CancellationToken cancellationToken = default)
        {
            var bootstrapServers = _configuration["Kafka:BootstrapServers"]
                ?? throw new InvalidOperationException("Не задан Kafka:BootstrapServers в appsettings.json.");
            var topic = _configuration["Kafka:SodirTopic"] ?? "sodir-ingest";

            var wellboreDevelopment = ResolvePath("Sodir:WellboreDevelopment");
            var wellboreExploration = ResolvePath("Sodir:WellboreExploration");
            var fieldProduction = ResolvePath("Sodir:FieldProductionMonthly");
            var fieldDescription = ResolvePath("Sodir:FieldDescription");

            using var producer = new ProducerBuilder<string, string>(
                new ProducerConfig { BootstrapServers = bootstrapServers }).Build();

            var counters = new Counters();

            PublishWellbores(producer, topic, wellboreDevelopment, "development", counters, cancellationToken);
            PublishWellbores(producer, topic, wellboreExploration, "exploration", counters, cancellationToken);
            PublishFieldProduction(producer, topic, fieldProduction, counters);
            PublishFieldDescriptions(producer, topic, fieldDescription, counters);

            producer.Flush(TimeSpan.FromSeconds(30));

            _logger.LogInformation(
                "SODIR опубликовано в {Topic}: стволов {Wellbores}, помесячной добычи {Monthly}, описаний {Descriptions}",
                topic,
                counters.Wellbores,
                counters.Monthly,
                counters.Descriptions);

            return Task.CompletedTask;
        }

        private void PublishWellbores(
            IProducer<string, string> producer,
            string topic,
            string? path,
            string category,
            Counters counters,
            CancellationToken cancellationToken)
        {
            if (path is null)
            {
                return;
            }

            var table = CsvTable.Load(path);
            var count = 0;
            foreach (var wellbore in SodirParsers.ParseWellbores(table, category))
            {
                cancellationToken.ThrowIfCancellationRequested();
                Publish(producer, topic, wellbore.NpdidWellbore.ToString(CultureInfo.InvariantCulture),
                    new SodirWellboreEvent { Data = wellbore });
                count++;
            }

            counters.Wellbores += count;
            _logger.LogInformation("SODIR стволы ({Category}): опубликовано {Count}", category, count);
        }

        private void PublishFieldProduction(
            IProducer<string, string> producer,
            string topic,
            string? path,
            Counters counters)
        {
            if (path is null)
            {
                return;
            }

            var table = CsvTable.Load(path);
            var count = 0;
            foreach (var monthly in SodirParsers.ParseFieldProductionMonthly(table))
            {
                Publish(producer, topic, monthly.NpdidInformationCarrier.ToString(CultureInfo.InvariantCulture),
                    new SodirFieldProductionMonthlyEvent { Data = monthly });
                count++;
            }

            counters.Monthly += count;
            _logger.LogInformation("SODIR помесячная добыча: опубликовано {Count}", count);
        }

        private void PublishFieldDescriptions(
            IProducer<string, string> producer,
            string topic,
            string? path,
            Counters counters)
        {
            if (path is null)
            {
                return;
            }

            var table = CsvTable.Load(path);
            var count = 0;
            foreach (var description in SodirParsers.ParseFieldDescriptions(table))
            {
                Publish(producer, topic, description.NpdidField.ToString(CultureInfo.InvariantCulture),
                    new SodirFieldDescriptionEvent { Data = description });
                count++;
            }

            counters.Descriptions += count;
            _logger.LogInformation("SODIR описания месторождений: опубликовано {Count}", count);
        }

        private void Publish<T>(IProducer<string, string> producer, string topic, string key, T evt)
        {
            var value = JsonSerializer.Serialize(evt, MessagingJson.Options);
            producer.Produce(topic, new Message<string, string> { Key = key, Value = value }, report =>
            {
                if (report.Error.IsError)
                {
                    _logger.LogError("Ошибка доставки в Kafka: {Reason}", report.Error.Reason);
                }
            });
        }

        private string? ResolvePath(string key)
        {
            var configured = _configuration[key];
            if (string.IsNullOrWhiteSpace(configured))
            {
                _logger.LogWarning("Не задан путь {Key}; датасет пропущен", key);
                return null;
            }

            var path = Path.GetFullPath(configured);
            if (!File.Exists(path))
            {
                _logger.LogError("CSV-файл не найден: {Path}", path);
                return null;
            }

            return path;
        }

        private sealed class Counters
        {
            public int Wellbores;
            public int Monthly;
            public int Descriptions;
        }
    }
}
