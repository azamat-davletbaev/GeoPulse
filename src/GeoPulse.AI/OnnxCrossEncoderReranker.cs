using Microsoft.Extensions.Logging;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Microsoft.ML.Tokenizers;

namespace GeoPulse.AI
{
    /// <summary>
    /// Легковесный ONNX cross-encoder реранкер (например, INT8 <c>Xenova/ms-marco-MiniLM-L-6-v2</c>,
    /// ~23 МБ): оценивает пары (запрос, чанк) и возвращает сигмоиду логита релевантности. Работает
    /// целиком in-process в WebAPI (без новых контейнеров), укладываясь в бюджет 3 ГБ RAM.
    /// Безопасная деградация: если файлы <c>model.onnx</c>/<c>vocab.txt</c> отсутствуют или
    /// <see cref="AiRagOptions.EnableReranker"/> = false, <see cref="IsAvailable"/> = false и поиск
    /// откатывается на стандартный Qdrant TopK/ScoreThreshold без ошибок.
    /// </summary>
    public sealed class OnnxCrossEncoderReranker : IReranker, IDisposable
    {
        /// <summary>Максимальная длина входа cross-encoder (BERT-подобные модели — 512 токенов).</summary>
        private const int MaxTokens = 512;

        /// <summary>Три служебных токена пары: [CLS] query [SEP] document [SEP].</summary>
        private const int SpecialTokens = 3;

        private readonly InferenceSession? _session;
        private readonly BertTokenizer? _tokenizer;
        private readonly bool _hasTokenTypeIds;
        private readonly string? _outputName;

        /// <summary>Реранкер загружен и готов к скорингу.</summary>
        public bool IsAvailable => _session is not null && _tokenizer is not null;

        /// <summary>Создаёт реранкер из каталога модели; при любой ошибке — недоступный (без исключения).</summary>
        /// <param name="options">Настройки Advanced RAG (флаг и путь к модели).</param>
        /// <param name="logger">Логгер.</param>
        public OnnxCrossEncoderReranker(AiRagOptions options, ILogger<OnnxCrossEncoderReranker> logger)
        {
            if (!options.EnableReranker)
            {
                logger.LogInformation(
                    "ONNX cross-encoder реранкер отключён (AI:Rag:EnableReranker = false) — " +
                    "поиск работает по стандартному Qdrant TopK/ScoreThreshold.");
                return;
            }

            var modelPath = ResolvePath(options.RerankerModelPath, "model.onnx");
            var vocabPath = ResolvePath(options.RerankerModelPath, "vocab.txt");
            if (!File.Exists(modelPath) || !File.Exists(vocabPath))
            {
                logger.LogInformation(
                    "ONNX cross-encoder реранкер недоступен: файлы модели не найдены ({ModelPath}, {VocabPath}) — " +
                    "поиск работает по стандартному Qdrant TopK/ScoreThreshold.",
                    modelPath,
                    vocabPath);
                return;
            }

            try
            {
                _session = new InferenceSession(modelPath);
                _tokenizer = BertTokenizer.Create(vocabPath, new BertOptions
                {
                    LowerCaseBeforeTokenization = true
                });
                _hasTokenTypeIds = _session.InputMetadata.ContainsKey("token_type_ids");
                _outputName = _session.OutputMetadata.Keys.FirstOrDefault();
                logger.LogInformation("ONNX cross-encoder реранкер загружен: {ModelPath}", modelPath);
            }
            catch (Exception ex)
            {
                _session?.Dispose();
                _session = null;
                _tokenizer = null;
                _outputName = null;
                logger.LogWarning(
                    ex,
                    "Не удалось загрузить ONNX-реранкер из {ModelPath} — поиск работает без реранкера.",
                    modelPath);
            }
        }

        /// <inheritdoc />
        public Task<double[]> ScoreAsync(
            string query,
            IReadOnlyList<string> documents,
            CancellationToken cancellationToken = default)
        {
            if (_session is null || _tokenizer is null || documents.Count == 0)
            {
                return Task.FromResult(Array.Empty<double>());
            }

            return Task.Run(() => Score(query, documents, cancellationToken), cancellationToken);
        }

        private double[] Score(string query, IReadOnlyList<string> documents, CancellationToken cancellationToken)
        {
            var scores = new double[documents.Count];
            for (var index = 0; index < documents.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                scores[index] = ScorePair(query, documents[index]);
            }

            return scores;
        }

        private double ScorePair(string query, string document)
        {
            var (inputIds, tokenTypeIds) = BuildInputs(query, document);
            var sequenceLength = inputIds.Length;
            var attentionMask = new long[sequenceLength];
            Array.Fill(attentionMask, 1L);

            var inputs = new List<NamedOnnxValue>(3)
            {
                NamedOnnxValue.CreateFromTensor(
                    "input_ids",
                    new DenseTensor<long>(inputIds, new[] { 1, sequenceLength })),
                NamedOnnxValue.CreateFromTensor(
                    "attention_mask",
                    new DenseTensor<long>(attentionMask, new[] { 1, sequenceLength }))
            };
            if (_hasTokenTypeIds)
            {
                inputs.Add(NamedOnnxValue.CreateFromTensor(
                    "token_type_ids",
                    new DenseTensor<long>(tokenTypeIds, new[] { 1, sequenceLength })));
            }

            using var results = _session!.Run(inputs);
            var output = _outputName is not null
                ? results.First(result => result.Name == _outputName)
                : results[0];
            var logit = output.AsTensor<float>().ToArray()[0];
            return Sigmoid(logit);
        }

        /// <summary>
        /// Строит входы BERT-пары <c>[CLS] query [SEP] document [SEP]</c> длиной не более
        /// <see cref="MaxTokens"/> токенов (при переполнении усекается документ, затем запрос).
        /// </summary>
        private (long[] InputIds, long[] TokenTypeIds) BuildInputs(string query, string document)
        {
            var tokenizer = _tokenizer!;
            var queryIds = tokenizer.EncodeToIds(query ?? string.Empty, true, true);
            var documentIds = tokenizer.EncodeToIds(document ?? string.Empty, true, true);

            var budget = MaxTokens - SpecialTokens;
            var queryCount = Math.Min(queryIds.Count, budget);
            var documentBudget = Math.Max(0, budget - queryCount);
            var documentCount = Math.Min(documentIds.Count, documentBudget);

            var querySlice = new List<int>(queryCount);
            for (var i = 0; i < queryCount; i++)
            {
                querySlice.Add(queryIds[i]);
            }

            var documentSlice = new List<int>(documentCount);
            for (var i = 0; i < documentCount; i++)
            {
                documentSlice.Add(documentIds[i]);
            }

            var combined = tokenizer.BuildInputsWithSpecialTokens(querySlice, documentSlice);
            var inputIds = new long[combined.Count];
            var index = 0;
            foreach (var id in combined)
            {
                inputIds[index++] = id;
            }

            // token_type_ids: [CLS] query [SEP] = 0, document [SEP] = 1 (стандарт BERT-пары).
            var tokenTypeIds = new long[inputIds.Length];
            for (var i = queryCount + 2; i < tokenTypeIds.Length; i++)
            {
                tokenTypeIds[i] = 1;
            }

            return (inputIds, tokenTypeIds);
        }

        private static double Sigmoid(double value) => 1.0 / (1.0 + Math.Exp(-value));

        private static string ResolvePath(string configuredPath, string fileName)
        {
            var directory = string.IsNullOrWhiteSpace(configuredPath)
                ? Path.Combine(AppContext.BaseDirectory, "models", "reranker")
                : Path.IsPathRooted(configuredPath)
                    ? configuredPath
                    : Path.Combine(AppContext.BaseDirectory, configuredPath);
            return Path.Combine(directory, fileName);
        }

        /// <inheritdoc />
        public void Dispose() => _session?.Dispose();
    }
}
