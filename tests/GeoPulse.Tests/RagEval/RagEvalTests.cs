namespace GeoPulse.Tests.RagEval;

/// <summary>
/// Он-деманд бенчмарк RagEval: помечен Trait Category=RagEval, поэтому исключён из обычного
/// прогона CI (`--filter "Category!=RagEval"`) и запускается вручную:
/// `dotnet test tests/GeoPulse.Tests --filter "Category=RagEval"`.
/// Если RAGEVAL_BASE_URL недоступен, тест чисто пропускается (xUnit Skip на discovery).
/// </summary>
[Trait("Category", "RagEval")]
public sealed class RagEvalTests
{
    [RagEvalFact]
    public async Task Benchmark_RunsGoldenDataset_AndWritesReport()
    {
        var config = RagEvalConfig.FromEnvironment();
        var runner = new RagEvalRunner(config);

        var report = await runner.RunAndWriteAsync();

        Assert.Equal(RagEvalDataset.ExpectedCaseCount, report.Results.Count);
        Assert.True(File.Exists(RagEvalReportFormatter.ResolveDocsReportPath()));
    }
}

/// <summary>
/// Факт для RagEval: на этапе discovery проверяет доступность сервиса RAGEVAL_BASE_URL и,
/// если он недоступен, выставляет Skip с понятной причиной (в xUnit v2 нет динамического skip).
/// </summary>
public sealed class RagEvalFactAttribute : FactAttribute
{
    public RagEvalFactAttribute()
    {
        try
        {
            var config = RagEvalConfig.FromEnvironment();
            if (!RagEvalReachability.IsReachable(config.BaseUrl, TimeSpan.FromSeconds(2)))
            {
                Skip = $"RagEval: сервис {config.BaseUrl} недоступен. Запустите WebAPI или задайте RAGEVAL_BASE_URL.";
            }
        }
        catch (Exception ex)
        {
            Skip = $"RagEval: некорректная конфигурация RagEval ({ex.Message}).";
        }
    }
}

/// <summary>Проверка доступности HTTP-эндпоинта для discovery-time skip.</summary>
internal static class RagEvalReachability
{
    public static bool IsReachable(Uri baseUrl, TimeSpan timeout)
    {
        try
        {
            using var handler = new SocketsHttpHandler { ConnectTimeout = timeout };
            using var client = new HttpClient(handler) { Timeout = timeout };
            using var cancellation = new CancellationTokenSource(timeout);
            using var response = client
                .GetAsync(new Uri(baseUrl, "health"), HttpCompletionOption.ResponseHeadersRead, cancellation.Token)
                .GetAwaiter()
                .GetResult();
            _ = response.StatusCode;
            // Любой HTTP-ответ (даже 4xx/5xx) означает, что сервис запущен и отвечает.
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
