using Microsoft.Extensions.AI;
using Qdrant.Client;
using Qdrant.Client.Grpc;

namespace GeoPulse.AI
{
    /// <summary>Один результат поиска по документам.</summary>
    public sealed record DocumentSearchResult(
        string? SourceType,
        string? FieldName,
        string? WellName,
        string? Heading,
        string Content,
        string? SourceRef,
        double Score);

    /// <summary>
    /// Гибридный поиск по <c>geopulse_docs</c>: вектор по эмбеддингу запроса плюс
    /// keyword-фильтр по payload (например, точное имя месторождения). Для keyword-
    /// условия используется payload full-text/индекс на <c>content</c>.
    /// </summary>
    public sealed class DocumentSearchService : IDocumentSearchService
    {
        private readonly QdrantClient _client;
        private readonly IEmbeddingGenerator<string, Embedding<float>> _embedder;
        private readonly QdrantOptions _options;
        private readonly AiSearchOptions _searchOptions;
        private readonly QdrantCollectionInitializer _initializer;

        /// <summary>Конструктор.</summary>
        public DocumentSearchService(
            QdrantClient client,
            IEmbeddingGenerator<string, Embedding<float>> embedder,
            QdrantOptions options,
            AiSearchOptions searchOptions,
            QdrantCollectionInitializer initializer)
        {
            _client = client;
            _embedder = embedder;
            _options = options;
            _searchOptions = searchOptions;
            _initializer = initializer;
        }

        /// <summary>Ищет ближайшие чанки и опционально фильтрует по имени месторождения/ключевому слову.</summary>
        /// <param name="query">Поисковый запрос.</param>
        /// <param name="topK">Число результатов.</param>
        /// <param name="fieldName">Точное имя месторождения (payload field_name) для фильтра.</param>
        /// <param name="scoreThreshold">
        /// Порог близости: чанки с меньшим score отбрасываются, чтобы в контекст LLM не попадали
        /// нерелевантные фрагменты. Значение по умолчанию 0.55; <c>null</c> — взять из конфигурации
        /// (<c>AI:Search:ScoreThreshold</c>).
        /// </param>
        /// <param name="cancellationToken">Токен отмены.</param>
        public async Task<IReadOnlyList<DocumentSearchResult>> SearchAsync(
            string query,
            int topK = 5,
            string? fieldName = null,
            float? scoreThreshold = 0.55f,
            CancellationToken cancellationToken = default)
        {
            await _initializer.EnsureAsync(cancellationToken);

            var embedding = await _embedder.GenerateAsync(new[] { query }, cancellationToken: cancellationToken);
            var vector = embedding[0].Vector.ToArray();
            var threshold = scoreThreshold ?? _searchOptions.ScoreThreshold;

            Filter? filter = null;
            if (!string.IsNullOrWhiteSpace(fieldName))
            {
                filter = new Filter();
                filter.Must.Add(new Condition
                {
                    Field = new FieldCondition
                    {
                        Key = "field_name",
                        Match = new Match { Keyword = fieldName }
                    }
                });
            }

            var scored = await _client.QueryAsync(
                _options.Collection,
                query: vector,
                filter: filter,
                limit: (ulong)Math.Max(1, topK),
                scoreThreshold: threshold,
                cancellationToken: cancellationToken);

            return scored
                .Select(point => new DocumentSearchResult(
                    GetString(point.Payload, "source_type"),
                    GetString(point.Payload, "field_name"),
                    GetString(point.Payload, "well_name"),
                    GetString(point.Payload, "heading"),
                    GetString(point.Payload, "content") ?? string.Empty,
                    GetString(point.Payload, "source_ref"),
                    point.Score))
                .ToList();
        }

        private static string? GetString(IDictionary<string, Value> payload, string key) =>
            payload.TryGetValue(key, out var value) ? value.StringValue : null;
    }
}
