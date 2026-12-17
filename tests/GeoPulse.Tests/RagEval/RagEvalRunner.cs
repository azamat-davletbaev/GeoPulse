namespace GeoPulse.Tests.RagEval;

/// <summary>
/// Оркестратор бенчмарка RagEval: прогоняет golden_dataset.json через POST /api/documents/ask,
/// считает детерминированные метрики, оценки LLM-судьи и пишет Markdown-отчёт.
/// </summary>
public sealed class RagEvalRunner
{
    private const double RecallPassThreshold = 0.5;

    private readonly RagEvalConfig _config;

    /// <summary>Конструктор.</summary>
    public RagEvalRunner(RagEvalConfig config) => _config = config;

    /// <summary>Прогоняет все кейсы датасета и возвращает отчёт (без записи файла).</summary>
    public async Task<RagEvalReport> RunAsync(CancellationToken cancellationToken = default)
    {
        var dataset = RagEvalDataset.Load();
        RagEvalDataset.Validate(dataset);

        using var api = new RagEvalApiClient(_config);
        using var judge = new RagEvalJudge(_config);

        var results = new List<RagEvalCaseResult>(dataset.Cases.Count);
        foreach (var evalCase in dataset.Cases)
        {
            results.Add(await EvaluateAsync(evalCase, api, judge, cancellationToken).ConfigureAwait(false));
        }

        return new RagEvalReport
        {
            GeneratedAt = DateTimeOffset.UtcNow,
            BaseUrl = _config.BaseUrl.ToString(),
            JudgeModel = _config.JudgeModel,
            Results = results
        };
    }

    /// <summary>Прогоняет бенчмарк и пишет отчёт в docs/rag-eval-report.md (или в указанный путь).</summary>
    public async Task<RagEvalReport> RunAndWriteAsync(
        string? reportPath = null,
        CancellationToken cancellationToken = default)
    {
        var report = await RunAsync(cancellationToken).ConfigureAwait(false);
        var markdown = RagEvalReportFormatter.Format(report);
        RagEvalReportFormatter.Write(markdown, reportPath ?? RagEvalReportFormatter.ResolveDocsReportPath());
        return report;
    }

    private static async Task<RagEvalCaseResult> EvaluateAsync(
        GoldenCase evalCase,
        RagEvalApiClient api,
        RagEvalJudge judge,
        CancellationToken cancellationToken)
    {
        try
        {
            var apiResult = await api.AskAsync(evalCase, cancellationToken).ConfigureAwait(false);
            var recall = RagEvalMetrics.ContextRecall(evalCase, apiResult.Sources);
            var citationCorrect = RagEvalMetrics.CitationCorrect(evalCase, apiResult.Answer);
            var verdict = await judge.JudgeAsync(evalCase, apiResult, cancellationToken).ConfigureAwait(false);

            var recallOk = recall is null || recall.Value >= RecallPassThreshold;

            return new RagEvalCaseResult
            {
                Case = evalCase,
                Answer = apiResult.Answer,
                Sources = apiResult.Sources,
                ContextRecall = recall,
                CitationCorrect = citationCorrect,
                LatencyMs = apiResult.LatencyMs,
                Judge = verdict,
                Passed = citationCorrect && recallOk
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new RagEvalCaseResult
            {
                Case = evalCase,
                Answer = string.Empty,
                Sources = Array.Empty<DocumentSearchResult>(),
                Error = ex.Message,
                Passed = false
            };
        }
    }
}
