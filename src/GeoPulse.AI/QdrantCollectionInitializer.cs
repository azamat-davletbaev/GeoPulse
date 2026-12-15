using Microsoft.Extensions.Logging;
using Qdrant.Client;
using Qdrant.Client.Grpc;

namespace GeoPulse.AI
{
    /// <summary>
    /// Идемпотентно создаёт коллекцию Qdrant <c>geopulse_docs</c> и payload-индекс
    /// на <c>content</c> (full-text) для гибридного поиска (вектор + keyword-фильтр).
    /// Если размерность вектора существующей коллекции не совпадает с
    /// <c>AI:Embedding:Dimensions</c> (например, после смены модели 768 → 1024),
    /// коллекция пересоздаётся под новую размерность.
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
                    await CreateCollectionAsync(cancellationToken);
                }
                else
                {
                    await EnsureVectorSizeAsync(cancellationToken);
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

        /// <summary>Создаёт коллекцию под размерность из конфигурации (AI:Embedding:Dimensions).</summary>
        private async Task CreateCollectionAsync(CancellationToken cancellationToken)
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

        /// <summary>
        /// Сверяет размерность вектора существующей коллекции с конфигурацией. При смене
        /// embedding-модели (например, 768 → 1024 у bge-m3) коллекция пересоздаётся, чтобы
        /// повторная индексация работала без ручного удаления и без ошибок размерности.
        /// </summary>
        private async Task EnsureVectorSizeAsync(CancellationToken cancellationToken)
        {
            ulong? existingSize;
            try
            {
                var info = await _client.GetCollectionInfoAsync(_options.Collection, cancellationToken);
                var vectors = info.Config.Params.VectorsConfig;
                // Именованные векторы (ParamsMap) не используем — размерность берём только из Params.
                existingSize = vectors.ConfigCase == VectorsConfig.ConfigOneofCase.Params
                    ? vectors.Params.Size
                    : null;
            }
            catch (Exception ex)
            {
                // Не удалось прочитать конфигурацию — не мешаем работе, проверим при следующем вызове.
                _logger.LogDebug(ex, "Qdrant: не удалось получить размерность коллекции {Collection}", _options.Collection);
                return;
            }

            var expected = (ulong)_embedding.Dimensions;
            if (existingSize is null || existingSize.Value == expected)
            {
                return;
            }

            _logger.LogWarning(
                "Qdrant: коллекция {Collection} имеет размерность {Existing} вместо {Expected} — " +
                "пересоздаём коллекцию (потребуется переиндексация документов)",
                _options.Collection,
                existingSize.Value,
                expected);

            try
            {
                await _client.DeleteCollectionAsync(_options.Collection, cancellationToken: cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Qdrant: не удалось удалить коллекцию {Collection} с несовместимой размерностью {Existing}",
                    _options.Collection,
                    existingSize.Value);
                return;
            }

            await CreateCollectionAsync(cancellationToken);
        }
    }
}
