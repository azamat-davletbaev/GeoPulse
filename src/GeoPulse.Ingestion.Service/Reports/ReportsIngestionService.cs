using System.Text.Json;
using Confluent.Kafka;
using GeoPulse.Core.Events;
using GeoPulse.Core.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace GeoPulse.Ingestion.Service.Reports
{
    /// <summary>
    /// Импорт повествовательных отчётов Volve для RAG. Индексируются только текстовые
    /// документы (PDF-отчёты о месторождении, Well Summary, планы бурения *_PLAN.txt);
    /// числовые survey-отчёты (Standard Survey Report, файлы *_ACTUAL) пропускаются —
    /// координаты траекторий уже лежат в PostgreSQL и замусорили бы векторный поиск.
    /// Текст режется на чанки на этапе импорта: каждый чанк — отдельное событие
    /// report.document (сообщения Kafka остаются небольшими, вплоть до крупных PDF).
    /// </summary>
    public sealed class ReportsIngestionService
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<ReportsIngestionService> _logger;

        /// <summary>Конструктор.</summary>
        public ReportsIngestionService(IConfiguration configuration, ILogger<ReportsIngestionService> logger)
        {
            _configuration = configuration;
            _logger = logger;
        }

        /// <summary>Разбирает повествовательные отчёты и публикует чанки report.document в sodir-ingest.</summary>
        public Task RunAsync(CancellationToken cancellationToken = default)
        {
            var bootstrapServers = _configuration["Kafka:BootstrapServers"]
                ?? throw new InvalidOperationException("Не задан Kafka:BootstrapServers в appsettings.json.");
            var topic = _configuration["Kafka:SodirTopic"] ?? "sodir-ingest";

            var maxChars = _configuration.GetValue("Reports:ChunkChars", 1800);
            var overlap = _configuration.GetValue("Reports:ChunkOverlap", 200);
            if (maxChars <= 0)
            {
                maxChars = 1800;
            }

            if (overlap < 0 || overlap >= maxChars)
            {
                overlap = Math.Max(0, maxChars / 10);
            }

            var files = DiscoverFiles();
            if (files.Count == 0)
            {
                _logger.LogWarning(
                    "Отчёты Volve не найдены: проверьте Reports:FieldReportsRoot и Reports:WellTechnicalRoot");
                return Task.CompletedTask;
            }

            using var producer = new ProducerBuilder<string, string>(
                new ProducerConfig { BootstrapServers = bootstrapServers }).Build();

            var filesProcessed = 0;
            var filesSkipped = 0;
            var chunksPublished = 0;

            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();

                string text;
                try
                {
                    text = ReportDocumentParser.ReadText(file.Path);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Не удалось извлечь текст отчёта: {Path}", file.Path);
                    filesSkipped++;
                    continue;
                }

                if (string.IsNullOrWhiteSpace(text))
                {
                    _logger.LogWarning("Пустой текст отчёта (пропуск): {Path}", file.Path);
                    filesSkipped++;
                    continue;
                }

                var chunks = TextChunker.Split(text, maxChars, overlap);
                var (fieldName, wellName, heading) = Describe(file);
                var documentId = Path.GetRelativePath(file.Root, file.Path).Replace('\\', '/');
                var key = string.IsNullOrWhiteSpace(wellName) ? fieldName : wellName;
                if (string.IsNullOrWhiteSpace(key))
                {
                    key = "VOLVE";
                }

                for (var index = 0; index < chunks.Count; index++)
                {
                    var document = new ReportDocumentData
                    {
                        SourceType = file.SourceType,
                        FieldName = fieldName,
                        WellName = wellName,
                        Heading = heading,
                        Content = chunks[index],
                        SourceRef = $"{file.SourceType}:{documentId}:{index}",
                        ChunkIndex = index
                    };

                    Publish(producer, topic, key, new ReportDocumentEvent { Data = document });
                    chunksPublished++;
                }

                filesProcessed++;
            }

            producer.Flush(TimeSpan.FromSeconds(30));

            _logger.LogInformation(
                "Отчёты Volve: файлов {Files}, пропущено {Skipped}, чанков опубликовано в {Topic}: {Chunks}",
                filesProcessed, filesSkipped, topic, chunksPublished);

            return Task.CompletedTask;
        }

        private List<ReportFile> DiscoverFiles()
        {
            var files = new List<ReportFile>();

            // Отчёты о месторождении: все PDF под data/volve_reports (Discovery_report, Volve PUD).
            if (TryResolveDirectory("Reports:FieldReportsRoot", out var fieldRoot))
            {
                foreach (var path in Directory.EnumerateFiles(fieldRoot, "*.pdf", SearchOption.AllDirectories))
                {
                    files.Add(new ReportFile(path, fieldRoot, "field_report"));
                }
            }

            if (TryResolveDirectory("Reports:WellTechnicalRoot", out var wellRoot))
            {
                // Только повествовательные Well Summary PDF — Standard Survey Report пропускаем.
                foreach (var path in Directory.EnumerateFiles(wellRoot, "Well Summary*.pdf", SearchOption.AllDirectories))
                {
                    files.Add(new ReportFile(path, wellRoot, "well_summary"));
                }

                // Только планы бурения *_PLAN.txt (числовые survey-файлы без расширения пропускаем).
                foreach (var path in Directory.EnumerateFiles(wellRoot, "*_PLAN.txt", SearchOption.AllDirectories))
                {
                    files.Add(new ReportFile(path, wellRoot, "plan_report"));
                }
            }

            return files;
        }

        private bool TryResolveDirectory(string key, out string fullPath)
        {
            var configured = _configuration[key];
            if (string.IsNullOrWhiteSpace(configured))
            {
                _logger.LogWarning("Не задан путь {Key}; отчёты из каталога пропущены", key);
                fullPath = string.Empty;
                return false;
            }

            fullPath = Path.GetFullPath(configured);
            if (!Directory.Exists(fullPath))
            {
                _logger.LogError("Каталог отчётов не найден: {Path}", fullPath);
                return false;
            }

            return true;
        }

        private static (string FieldName, string WellName, string Heading) Describe(ReportFile file)
        {
            var heading = Path.GetFileNameWithoutExtension(file.Path).Trim();
            var parent = Path.GetFileName(Path.GetDirectoryName(file.Path));
            parent = string.IsNullOrWhiteSpace(parent) ? string.Empty : parent.Trim();

            // Well Summary и планы привязаны к стволу (имя каталога), отчёты о месторождении — нет.
            return file.SourceType == "field_report"
                ? ("VOLVE", string.Empty, heading)
                : ("VOLVE", parent, heading);
        }

        private void Publish(
            IProducer<string, string> producer,
            string topic,
            string key,
            ReportDocumentEvent evt)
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

        private sealed record ReportFile(string Path, string Root, string SourceType);
    }
}
