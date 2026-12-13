using GeoPulse.Core.Events;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Qdrant.Client;
using Qdrant.Client.Grpc;

namespace GeoPulse.AI
{
    /// <summary>
    /// Индексирует описание месторождения SODIR в Qdrant: чанкует текст, считает
    /// эмбеддинги и делает upsert точек с детерминированным UUID (идемпотентно).
    /// </summary>
    public sealed class DocumentIndexer
    {
        private readonly QdrantClient _client;
        private readonly IEmbeddingGenerator<string, Embedding<float>> _embedder;
        private readonly QdrantOptions _options;
        private readonly QdrantCollectionInitializer _initializer;
        private readonly ILogger<DocumentIndexer> _logger;

        /// <summary>Конструктор.</summary>
        public DocumentIndexer(
            QdrantClient client,
            IEmbeddingGenerator<string, Embedding<float>> embedder,
            QdrantOptions options,
            QdrantCollectionInitializer initializer,
            ILogger<DocumentIndexer> logger)
        {
            _client = client;
            _embedder = embedder;
            _options = options;
            _initializer = initializer;
            _logger = logger;
        }

        /// <summary>
        /// Чанкует и индексирует описание поля. Возвращает число записанных чанков.
        /// </summary>
        public async Task<int> IndexFieldDescriptionAsync(
            SodirFieldDescriptionData document,
            CancellationToken cancellationToken = default)
        {
            await _initializer.EnsureAsync(cancellationToken);

            var chunks = TextChunker.Split(document.Text);
            if (chunks.Count == 0)
            {
                return 0;
            }

            var inputs = new List<string>(chunks.Count);
            foreach (var chunk in chunks)
            {
                inputs.Add($"{document.FieldName} — {document.Heading}\n{chunk}");
            }

            var embeddings = await _embedder.GenerateAsync(inputs, cancellationToken: cancellationToken);

            var points = new List<PointStruct>(chunks.Count);
            for (var index = 0; index < chunks.Count; index++)
            {
                var sourceRef = $"{document.NpdidField}:{document.Heading}:{index}";
                var point = new PointStruct
                {
                    Id = DeterministicPointId.FromString(sourceRef),
                    Vectors = embeddings[index].Vector.ToArray(),
                    Payload =
                    {
                        ["source_type"] = "field_description",
                        ["field_name"] = document.FieldName,
                        ["well_name"] = string.Empty,
                        ["heading"] = document.Heading,
                        ["content"] = chunks[index],
                        ["source_ref"] = sourceRef
                    }
                };

                points.Add(point);
            }

            await _client.UpsertAsync(_options.Collection, points, cancellationToken: cancellationToken);

            _logger.LogInformation(
                "Qdrant: поле {Field}/{Heading} проиндексировано ({Chunks} чанков)",
                document.FieldName,
                document.Heading,
                points.Count);

            return points.Count;
        }
    }
}
