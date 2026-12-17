using System.Diagnostics;
using GeoPulse.AI.Telemetry;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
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
        private readonly AiRagOptions _ragOptions;
        private readonly IReranker _reranker;
        private readonly QdrantCollectionInitializer _initializer;
        private readonly ILogger<DocumentSearchService> _logger;

        /// <summary>Конструктор.</summary>
        public DocumentSearchService(
            QdrantClient client,
            IEmbeddingGenerator<string, Embedding<float>> embedder,
            QdrantOptions options,
            AiSearchOptions searchOptions,
            AiRagOptions ragOptions,
            IReranker reranker,
            QdrantCollectionInitializer initializer,
            ILogger<DocumentSearchService>? logger = null)
        {
            _client = client;
            _embedder = embedder;
            _options = options;
            _searchOptions = searchOptions;
            _ragOptions = ragOptions;
            _reranker = reranker;
            _initializer = initializer;
            _logger = logger ?? NullLogger<DocumentSearchService>.Instance;
        }

        /// <summary>Ищет ближайшие чанки и опционально фильтрует по имени месторождения/ключевому слову.</summary>
        /// <param name="query">Поисковый запрос.</param>
        /// <param name="topK">Число результатов.</param>
        /// <param name="fieldName">
        /// Имя месторождения (payload <c>field_name</c>) для фильтра; регистр не важен —
        /// см. <see cref="QdrantFieldFilter"/> («Volve» находит «VOLVE»).
        /// </param>
        /// <param name="scoreThreshold">
        /// Порог близости: чанки с меньшим score отбрасываются, чтобы в контекст LLM не попадали
        /// нерелевантные фрагменты. Значение по умолчанию 0.48 (баланс: <c>bge-m3</c> сохраняет
        /// кросс-языковые совпадения, но шумные чанки со score ~0.45 отсекаются); <c>null</c> —
        /// взять из конфигурации (<c>AI:Search:ScoreThreshold</c>).
        /// </param>
        /// <param name="cancellationToken">Токен отмены.</param>
        public async Task<IReadOnlyList<DocumentSearchResult>> SearchAsync(
            string query,
            int topK = 5,
            string? fieldName = null,
            float? scoreThreshold = 0.48f,
            CancellationToken cancellationToken = default)
        {
            await _initializer.EnsureAsync(cancellationToken);

            using var activity = AiTelemetry.StartActivity("rag.search");

            var embeddingStart = Stopwatch.GetTimestamp();
            var embedding = await _embedder.GenerateAsync(new[] { query }, cancellationToken: cancellationToken);
            AiTelemetry.RecordStep("embedding", Stopwatch.GetElapsedTime(embeddingStart).TotalSeconds);

            var vector = embedding[0].Vector.ToArray();
            var threshold = scoreThreshold ?? _searchOptions.ScoreThreshold;
            var requestedTopK = Math.Max(1, topK);

            var filter = QdrantFieldFilter.Create(fieldName);

            // Реранкер: берём расширенный пул кандидатов (CandidateTopK=15) с пониженным порогом
            // (MinScore=0.25), затем сортируем cross-encoder'ом и оставляем topK. Без модели —
            // стандартный Qdrant TopK/ScoreThreshold без ошибок.
            var useReranker = _reranker.IsAvailable;
            var fetchLimit = useReranker
                ? Math.Max(requestedTopK, Math.Max(1, _ragOptions.RerankerCandidateTopK))
                : requestedTopK;
            var fetchThreshold = useReranker
                ? Math.Min(threshold, _ragOptions.RerankerMinScore)
                : threshold;

            var qdrantStart = Stopwatch.GetTimestamp();
            var scored = await _client.QueryAsync(
                _options.Collection,
                query: vector,
                filter: filter,
                limit: (ulong)fetchLimit,
                scoreThreshold: fetchThreshold,
                cancellationToken: cancellationToken);
            AiTelemetry.RecordStep("qdrant", Stopwatch.GetElapsedTime(qdrantStart).TotalSeconds);

            if (scored.Count > 0)
            {
                AiTelemetry.RecordTopScore(scored.Max(point => point.Score));
            }

            var results = scored
                .Select(point => new DocumentSearchResult(
                    GetString(point.Payload, "source_type"),
                    GetString(point.Payload, "field_name"),
                    GetString(point.Payload, "well_name"),
                    GetString(point.Payload, "heading"),
                    GetString(point.Payload, "content") ?? string.Empty,
                    GetString(point.Payload, "source_ref"),
                    point.Score))
                .ToList();

            if (results.Count > 0)
            {
                results = await RerankAsync(query, results, requestedTopK, cancellationToken);
            }

            return results;
        }

        /// <summary>
        /// Реранжирует кандидатов cross-encoder'ом (если модель доступна) и оставляет не более
        /// <paramref name="topK"/> чанков. Инструментировано спаном <c>rag.rerank</c> с тегами
        /// <c>candidates_count</c>, <c>selected_count</c>, <c>reranker_enabled</c> и шагом
        /// <c>geopulse_rag_step_duration_seconds{step="rerank"}</c>. При отключённом реранкере
        /// или сбое скоринга возвращается исходный порядок Qdrant (graceful fallback).
        /// </summary>
        private async Task<List<DocumentSearchResult>> RerankAsync(
            string query,
            List<DocumentSearchResult> candidates,
            int topK,
            CancellationToken cancellationToken)
        {
            using var activity = AiTelemetry.StartActivity("rag.rerank");
            var rerankerEnabled = _reranker.IsAvailable;
            activity?.SetTag("candidates_count", candidates.Count);
            activity?.SetTag("reranker_enabled", rerankerEnabled);

            var selected = candidates;
            if (rerankerEnabled && candidates.Count > 1)
            {
                var rerankStart = Stopwatch.GetTimestamp();
                try
                {
                    var documents = candidates.Select(candidate => candidate.Content).ToList();
                    var scores = await _reranker.ScoreAsync(query, documents, cancellationToken);
                    if (scores.Length == candidates.Count)
                    {
                        selected = candidates
                            .Select((candidate, index) => candidate with { Score = scores[index] })
                            .OrderByDescending(candidate => candidate.Score)
                            .ToList();
                    }
                }
                catch (Exception ex)
                {
                    // Сбой скоринга не должен ломать поиск — остаётся порядок Qdrant.
                    _logger.LogWarning(
                        ex,
                        "ONNX-реранкер завершился ошибкой — возвращён исходный порядок Qdrant (кандидатов: {CandidateCount}).",
                        candidates.Count);
                    selected = candidates;
                }
                finally
                {
                    AiTelemetry.RecordStep("rerank", Stopwatch.GetElapsedTime(rerankStart).TotalSeconds);
                }
            }

            if (selected.Count > topK)
            {
                selected = selected.Take(topK).ToList();
            }

            activity?.SetTag("selected_count", selected.Count);
            return selected;
        }

        private static string? GetString(IDictionary<string, Value> payload, string key) =>
            payload.TryGetValue(key, out var value) ? value.StringValue : null;
    }
}
