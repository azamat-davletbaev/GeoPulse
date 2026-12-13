using Microsoft.Extensions.Logging;
using Qdrant.Client;
using Qdrant.Client.Grpc;

namespace GeoPulse.AI
{
    /// <summary>
    /// Идемпотентно создаёт коллекцию Qdrant <c>geopulse_docs</c> и payload-индекс
    /// на <c>content</c> (full-text) для гибридного поиска (вектор + keyword-фильтр).
    /// </summary>
    public sealed class QdrantCollectionInitializer
    {
        private readonly QdrantClient _client;
        private readonly QdrantOptions _options;
        private readonly AiEmbeddingOptions _embedding;
        private readonly ILogger<QdrantCollectionInitializer> _logger;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private volatile bool _ensured;

        /// <summary>Конструктор.</summary>
        public QdrantCollectionInitializer(
            QdrantClient client,
            QdrantOptions options,
            AiEmbeddingOptions embedding,
            ILogger<QdrantCollectionInitializer> logger)
        {
            _client = client;
            _options = options;
            _embedding = embedding;
            _logger = logger;
        }

        /// <summary>Гарантирует наличие коллекции и текстового индекса (идемпотентно, потокобезопасно).</summary>
        public async Task EnsureAsync(CancellationToken cancellationToken = default)
        {
            if (_ensured)
            {
                return;
            }

            await _gate.WaitAsync(cancellationToken);
            try
            {
                if (_ensured)
                {
                    return;
                }

                bool exists;
                try
                {
                    exists = await _client.CollectionExistsAsync(_options.Collection, cancellationToken);
                }
                catch
                {
                    // Qdrant недоступен — не кэшируем «готовность», повторим при следующем вызове.
                    return;
                }

                if (!exists)
                {
                    try
                    {
                        await _client.CreateCollectionAsync(
                            _options.Collection,
                            new VectorParams { Size = (ulong)_embedding.Dimensions, Distance = Distance.Cosine },
                            cancellationToken: cancellationToken);

                        _logger.LogInformation(
                            "Qdrant: коллекция {Collection} создана ({Dimensions} dims)",
                            _options.Collection,
                            _embedding.Dimensions);
                    }
                    catch (Exception ex)
                    {
                        // Гонка создания (параллельные запросы) — коллекция уже могла появиться.
                        _logger.LogDebug(ex, "Qdrant: коллекция {Collection} уже создана", _options.Collection);
                    }
                }

                try
                {
                    await _client.CreatePayloadIndexAsync(
                        _options.Collection,
                        "content",
                        PayloadSchemaType.Text,
                        cancellationToken: cancellationToken);
                }
                catch (Exception ex)
                {
                    // Индекс уже есть — индексация не должна падать из-за этого.
                    _logger.LogDebug(ex, "Qdrant: payload-индекс на content не создан (вероятно, уже существует)");
                }

                _ensured = true;
            }
            finally
            {
                _gate.Release();
            }
        }
    }
}
