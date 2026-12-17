using System.Globalization;

namespace GeoPulse.Tests.RagEval;

/// <summary>
/// Конфигурация прогона RagEval, читаемая из переменных окружения:
/// RAGEVAL_BASE_URL (по умолчанию http://localhost:5146) и RAGEVAL_JUDGE_*
/// (по умолчанию локальная Ollama http://localhost:11434/v1, модель qwen3:8b).
/// </summary>
public sealed record RagEvalConfig
{
    /// <summary>Базовый URL WebAPI по умолчанию (порт из launchSettings.json).</summary>
    public const string DefaultBaseUrl = "http://localhost:5146";

    /// <summary>OpenAI-совместимый эндпоинт модели-судьи по умолчанию (локальная Ollama).</summary>
    public const string DefaultJudgeEndpoint = "http://localhost:11434/v1";

    /// <summary>Модель-судья по умолчанию.</summary>
    public const string DefaultJudgeModel = "qwen3:8b";

    /// <summary>Базовый URL сервиса под оценкой (с завершающим слэшем).</summary>
    public required Uri BaseUrl { get; init; }

    /// <summary>OpenAI-совместимый эндпоинт модели-судьи (с завершающим слэшем).</summary>
    public required Uri JudgeEndpoint { get; init; }

    /// <summary>API-ключ модели-судьи (для Ollama не нужен).</summary>
    public string? JudgeApiKey { get; init; }

    /// <summary>Идентификатор модели-судьи.</summary>
    public required string JudgeModel { get; init; }

    /// <summary>
    /// Ротация X-Forwarded-For по запросам, чтобы 25 запросов не упирались в лимитер
    /// POST /api/documents/ask (15 запросов в минуту на IP). WebAPI за Caddy доверяет заголовку.
    /// </summary>
    public bool RotateForwardedForIp { get; init; } = true;

    /// <summary>Пауза между запросами (мс) как альтернатива ротации IP; 0 — без паузы.</summary>
    public int PaceMilliseconds { get; init; }

    /// <summary>Таймаут одного HTTP-запроса к сервису и модели-судье.</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(120);

    /// <summary>Собирает конфигурацию из переменных окружения, подставляя дефолты.</summary>
    public static RagEvalConfig FromEnvironment() => new()
    {
        BaseUrl = NormalizeBaseUrl(Read("RAGEVAL_BASE_URL"), DefaultBaseUrl),
        JudgeEndpoint = NormalizeBaseUrl(Read("RAGEVAL_JUDGE_ENDPOINT"), DefaultJudgeEndpoint),
        JudgeApiKey = Read("RAGEVAL_JUDGE_API_KEY"),
        JudgeModel = NonEmpty(Read("RAGEVAL_JUDGE_MODEL"), DefaultJudgeModel),
        RotateForwardedForIp = ParseBool(Read("RAGEVAL_ROTATE_IP"), true),
        PaceMilliseconds = ParseInt(Read("RAGEVAL_PACE_MS"), 0),
        RequestTimeout = TimeSpan.FromSeconds(ParseInt(Read("RAGEVAL_TIMEOUT_SEC"), 120))
    };

    private static string? Read(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static string NonEmpty(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value;

    private static Uri NormalizeBaseUrl(string? value, string fallback)
    {
        var raw = NonEmpty(value, fallback);
        if (!raw.EndsWith('/'))
        {
            raw += "/";
        }

        return new Uri(raw, UriKind.Absolute);
    }

    private static bool ParseBool(string? value, bool fallback) =>
        bool.TryParse(value, out var parsed) ? parsed : fallback;

    private static int ParseInt(string? value, int fallback) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : fallback;
}
