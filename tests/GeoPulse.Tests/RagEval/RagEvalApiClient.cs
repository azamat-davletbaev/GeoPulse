using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;

namespace GeoPulse.Tests.RagEval;

/// <summary>Ответ POST /api/documents/ask с замеренной латентностью.</summary>
public sealed record RagEvalApiResult(string Answer, IReadOnlyList<DocumentSearchResult> Sources, long LatencyMs);

/// <summary>
/// HTTP-клиент бенчмарка для POST /api/documents/ask. Поддерживает ротацию X-Forwarded-For
/// (чтобы 25 запросов не упирались в лимитер 15 req/min per-IP) и паузу между запросами,
/// а при ответе 429 — повтор с экспоненциальной задержкой.
/// </summary>
public sealed class RagEvalApiClient : IDisposable
{
    private const int MaxRateLimitRetries = 4;

    private readonly HttpClient _http;
    private readonly RagEvalConfig _config;
    private int _sequence;

    /// <summary>Конструктор.</summary>
    public RagEvalApiClient(RagEvalConfig config)
    {
        _config = config;
        _http = new HttpClient
        {
            BaseAddress = config.BaseUrl,
            Timeout = config.RequestTimeout
        };
    }

    /// <summary>Отправляет вопрос кейса и возвращает ответ с источниками и латентностью.</summary>
    public async Task<RagEvalApiResult> AskAsync(GoldenCase evalCase, CancellationToken cancellationToken = default)
    {
        if (_config.PaceMilliseconds > 0)
        {
            await Task.Delay(_config.PaceMilliseconds, cancellationToken).ConfigureAwait(false);
        }

        var index = Interlocked.Increment(ref _sequence);
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/documents/ask")
            {
                Content = JsonContent.Create(new { question = evalCase.Question, field = evalCase.Field })
            };

            if (_config.RotateForwardedForIp)
            {
                request.Headers.Remove("X-Forwarded-For");
                request.Headers.TryAddWithoutValidation("X-Forwarded-For", SyntheticIp(index, attempt));
            }

            var stopwatch = Stopwatch.StartNew();
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < MaxRateLimitRetries)
            {
                await Task.Delay(RetryDelay(response, attempt), cancellationToken).ConfigureAwait(false);
                continue;
            }

            response.EnsureSuccessStatusCode();
            var body = await response.Content
                .ReadFromJsonAsync<AskResponse>(cancellationToken: cancellationToken)
                .ConfigureAwait(false)
                ?? throw new InvalidOperationException("Пустой ответ POST /api/documents/ask.");

            return new RagEvalApiResult(
                body.Answer,
                body.Sources ?? Array.Empty<DocumentSearchResult>(),
                stopwatch.ElapsedMilliseconds);
        }
    }

    /// <summary>
    /// Синтетический IP из диапазона 198.18.0.0/15 (RFC 2544, для бенчмарков): каждый запрос
    /// получает свой адрес, чтобы не попасть в одну партицию rate limiter'а.
    /// </summary>
    private static string SyntheticIp(int index, int attempt)
    {
        var seed = (index * 7) + attempt + 1;
        return $"198.18.{(seed / 200) % 250}.{(seed % 200) + 1}";
    }

    private static TimeSpan RetryDelay(HttpResponseMessage response, int attempt)
    {
        if (response.Headers.RetryAfter?.Delta is { } delta && delta > TimeSpan.Zero)
        {
            return delta;
        }

        if (response.Headers.RetryAfter?.Date is { } date)
        {
            var wait = date - DateTimeOffset.UtcNow;
            if (wait > TimeSpan.Zero)
            {
                return wait;
            }
        }

        return TimeSpan.FromSeconds(Math.Pow(2, attempt) * 5);
    }

    /// <inheritdoc />
    public void Dispose() => _http.Dispose();
}
