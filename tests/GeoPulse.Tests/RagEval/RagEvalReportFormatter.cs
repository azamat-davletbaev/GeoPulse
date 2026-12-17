using System.Globalization;
using System.Text;

namespace GeoPulse.Tests.RagEval;

/// <summary>
/// Формирует Markdown-отчёт по прогону RagEval (сводка, разбивка по категориям, проваленные
/// кейсы) и пишет его в docs/rag-eval-report.md.
/// </summary>
public static class RagEvalReportFormatter
{
    public const string SummaryHeading = "## Сводка";
    public const string CategoriesHeading = "## По категориям";
    public const string FailedCasesHeading = "## Проваленные кейсы";
    public const string NoFailuresMessage = "Проваленных кейсов нет.";

    /// <summary>Форматирует отчёт в Markdown.</summary>
    public static string Format(RagEvalReport report)
    {
        var builder = new StringBuilder();
        builder.AppendLine("# GeoPulse RagEval — бенчмарк RAG & MCP");
        builder.AppendLine();
        builder.AppendLine($"- Сформирован: {report.GeneratedAt.ToString("u", CultureInfo.InvariantCulture)}");
        builder.AppendLine($"- Базовый URL: {report.BaseUrl}");
        builder.AppendLine($"- Модель-судья: {report.JudgeModel}");
        builder.AppendLine($"- Кейсов: {report.Results.Count} (провалено: {report.Results.Count(result => !result.Passed)})");
        builder.AppendLine();

        AppendSummary(builder, report);
        AppendCategories(builder, report);
        AppendFailedCases(builder, report);

        return builder.ToString();
    }

    /// <summary>Находит путь docs/rag-eval-report.md, поднимаясь от каталога тестов к корню репозитория.</summary>
    public static string ResolveDocsReportPath()
    {
        var root = FindRepositoryRoot()
            ?? throw new InvalidOperationException("Не найден корень репозитория (GeoPulse.slnx) для записи отчёта RagEval.");
        return Path.Combine(root, "docs", "rag-eval-report.md");
    }

    /// <summary>Пишет Markdown в файл, создавая каталоги при необходимости.</summary>
    public static void Write(string markdown, string path)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, markdown);
    }

    private static void AppendSummary(StringBuilder builder, RagEvalReport report)
    {
        builder.AppendLine(SummaryHeading);
        builder.AppendLine();
        builder.AppendLine("| Метрика | Значение |");
        builder.AppendLine("| --- | --- |");

        var recallResults = report.Results.Where(result => result.ContextRecall.HasValue).ToList();
        var recall = recallResults.Count > 0
            ? recallResults.Average(result => result.ContextRecall!.Value)
            : (double?)null;
        var recallSuffix = recallResults.Count > 0 ? $" (по {recallResults.Count} кейсам)" : string.Empty;
        builder.AppendLine($"| Context Recall@5 (среднее) | {FormatScore(recall)}{recallSuffix} |");

        var citationCorrectCount = report.Results.Count(result => result.CitationCorrect);
        var citationAccuracy = report.Results.Count > 0
            ? (double)citationCorrectCount / report.Results.Count
            : 0d;
        builder.AppendLine(
            $"| Citation / Guardrail Accuracy | {FormatScore(citationAccuracy)} " +
            $"({citationCorrectCount}/{report.Results.Count}) |");

        builder.AppendLine($"| Faithfulness (LLM-судья) | {FormatScore(AverageJudge(report.Results, verdict => verdict.Faithfulness))} |");
        builder.AppendLine($"| Answer Relevance (LLM-судья) | {FormatScore(AverageJudge(report.Results, verdict => verdict.Relevance))} |");

        var latencyResults = report.Results.Where(result => result.LatencyMs > 0).ToList();
        var latency = latencyResults.Count > 0 ? latencyResults.Average(result => result.LatencyMs) : (double?)null;
        builder.AppendLine($"| Средняя латентность, мс | {FormatScore(latency)} |");
        builder.AppendLine($"| Провалено кейсов | {report.Results.Count(result => !result.Passed)} / {report.Results.Count} |");
        builder.AppendLine();
    }

    private static void AppendCategories(StringBuilder builder, RagEvalReport report)
    {
        builder.AppendLine(CategoriesHeading);
        builder.AppendLine();
        builder.AppendLine("| Категория | Кейсов | Recall@5 | Citation | Faithfulness | Relevance | Ср. латентность, мс |");
        builder.AppendLine("| --- | --- | --- | --- | --- | --- | --- |");

        foreach (var category in Enum.GetValues<RagEvalCategory>())
        {
            var results = report.Results.Where(result => result.Case.Category == category).ToList();
            if (results.Count == 0)
            {
                continue;
            }

            var recallValues = results
                .Where(result => result.ContextRecall.HasValue)
                .Select(result => result.ContextRecall!.Value)
                .ToList();
            var recall = recallValues.Count > 0 ? recallValues.Average() : (double?)null;
            var citation = (double)results.Count(result => result.CitationCorrect) / results.Count;
            var faithfulness = AverageJudge(results, verdict => verdict.Faithfulness);
            var relevance = AverageJudge(results, verdict => verdict.Relevance);
            var latency = results.Average(result => result.LatencyMs);

            builder.AppendLine(
                $"| {category} | {results.Count} | {FormatScore(recall)} | {FormatScore(citation)} | " +
                $"{FormatScore(faithfulness)} | {FormatScore(relevance)} | {FormatScore(latency)} |");
        }

        builder.AppendLine();
    }

    private static void AppendFailedCases(StringBuilder builder, RagEvalReport report)
    {
        builder.AppendLine(FailedCasesHeading);
        builder.AppendLine();

        var failed = report.Results.Where(result => !result.Passed).ToList();
        if (failed.Count == 0)
        {
            builder.AppendLine(NoFailuresMessage);
            builder.AppendLine();
            return;
        }

        foreach (var result in failed)
        {
            var recall = result.ContextRecall.HasValue ? FormatScore(result.ContextRecall) : "n/a";
            var judge = result.Judge is null
                ? "n/a"
                : $"faithfulness={FormatScore(result.Judge.Faithfulness)}, relevance={FormatScore(result.Judge.Relevance)}";
            var details = $"citation={(result.CitationCorrect ? "ok" : "fail")}, recall@5={recall}, {judge}";
            if (!string.IsNullOrWhiteSpace(result.Error))
            {
                details += $", error: {result.Error}";
            }

            builder.AppendLine($"- **{result.Case.Id}** ({result.Case.Category}): «{result.Case.Question}» — {details}");
        }

        builder.AppendLine();
    }

    private static double? AverageJudge(
        IReadOnlyList<RagEvalCaseResult> results,
        Func<JudgeVerdict, double> selector)
    {
        var verdicts = results.Where(result => result.Judge is not null).Select(result => result.Judge!).ToList();
        return verdicts.Count > 0 ? verdicts.Average(selector) : null;
    }

    private static string FormatScore(double? value) =>
        value.HasValue ? value.Value.ToString("0.000", CultureInfo.InvariantCulture) : "n/a";

    private static string? FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "GeoPulse.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        return null;
    }
}
