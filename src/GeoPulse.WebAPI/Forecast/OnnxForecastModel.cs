using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace GeoPulse.WebAPI.Forecast
{
    /// <summary>
    /// Обёртка над ONNX Runtime <see cref="InferenceSession"/> (регистрируется как Singleton).
    /// Безопасный fallback: если файл модели не найден или не загрузился — приложение не падает,
    /// <see cref="IsAvailable"/> становится false и /api/forecast вернёт 503.
    /// </summary>
    public sealed class OnnxForecastModel : IForecastModel, IDisposable
    {
        private readonly InferenceSession? _session;
        private readonly string? _inputName;
        private readonly ILogger<OnnxForecastModel> _logger;

        /// <summary>Модель загружена и готова к инференсу.</summary>
        public bool IsAvailable => _session is not null;

        /// <summary>Создаёт модель из файла ONNX; при любой ошибке — недоступная модель без исключения.</summary>
        /// <param name="modelPath">Путь к .onnx-файлу.</param>
        /// <param name="logger">Логгер (по умолчанию NullLogger — для контекста без DI).</param>
        public OnnxForecastModel(string modelPath, ILogger<OnnxForecastModel>? logger = null)
        {
            _logger = logger ?? NullLogger<OnnxForecastModel>.Instance;

            if (!File.Exists(modelPath))
            {
                _logger.LogWarning(
                    "Файл ONNX-модели прогноза не найден: {ModelPath} — /api/forecast вернёт 503.",
                    modelPath);
                return;
            }

            try
            {
                _session = new InferenceSession(modelPath);
                _inputName = _session.InputMetadata.Keys.First();
            }
            catch (Exception ex)
            {
                _session?.Dispose();
                _session = null;
                _inputName = null;
                _logger.LogWarning(
                    ex,
                    "Не удалось загрузить ONNX-модель прогноза {ModelPath} — /api/forecast вернёт 503.",
                    modelPath);
            }
        }

        /// <inheritdoc />
        public float Predict(ReadOnlyMemory<float> features)
        {
            if (_session is null || _inputName is null)
            {
                throw new InvalidOperationException("Модель прогноза недоступна.");
            }

            var data = features.ToArray();
            var tensor = new DenseTensor<float>(new Memory<float>(data), new[] { 1, data.Length });
            var inputs = new List<NamedOnnxValue>
            {
                NamedOnnxValue.CreateFromTensor(_inputName, tensor)
            };

            using var results = _session.Run(inputs);
            return results[0].AsTensor<float>().ToArray()[0];
        }

        /// <inheritdoc />
        public void Dispose() => _session?.Dispose();
    }
}
