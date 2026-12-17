namespace GeoPulse.Tests.RagEval;

/// <summary>
/// Детерминированные метрики RagEval: Context Recall@5 (ожидаемый источник найден в выдаче),
/// точность цитирования/гардрейлов (маркер [1С] / [БД GeoPulse] / [Field/Heading] / отказ).
/// </summary>
public static class RagEvalMetrics
{
    /// <summary>Глубина контекста RAG-эндпоинта по умолчанию.</summary>
    public const int TopK = 5;

    private static readonly string[] RefusalMarkers =
    [
        "не найден",
        "не найдено",
        "нет данных",
        "не располагаю",
        "не могу подтвердить",
        "не могу",
        "не обнаружен",
        "отсутств",
        "не содержится",
        "не указано",
        "не выдумыва",
        "неизвестн",
        "вне тематики",
        "не по теме"
    ];

    /// <summary>
    /// Context Recall@5: доля ожидаемых источников, найденных в топ-5 выдачи по FieldName/Heading/SourceRef.
    /// null — если кейс не проверяет документные источники (например, MCP-инструменты).
    /// </summary>
    public static double? ContextRecall(GoldenCase evalCase, IReadOnlyList<DocumentSearchResult> sources)
    {
        if (evalCase.ExpectedSources.Count == 0)
        {
            return null;
        }

        var top = sources.Take(TopK).ToList();
        var matched = evalCase.ExpectedSources.Count(expected => top.Any(source => SourceMatches(source, expected)));
        return (double)matched / evalCase.ExpectedSources.Count;
    }

    /// <summary>Совпадает ли источник с ожидаемым токеном (по FieldName, Heading или SourceRef).</summary>
    public static bool SourceMatches(DocumentSearchResult source, string token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        return Contains(source.FieldName, token)
            || Contains(source.Heading, token)
            || Contains(source.SourceRef, token);
    }

    /// <summary>
    /// Citation / Guardrail Accuracy: ответ содержит ожидаемый маркер цитирования/отказа
    /// и не содержит запрещённых сущностей (для гардрейл-кейсов).
    /// </summary>
    public static bool CitationCorrect(GoldenCase evalCase, string answer)
    {
        if (string.IsNullOrWhiteSpace(answer))
        {
            return false;
        }

        if (evalCase.Forbidden.Any(token => !string.IsNullOrWhiteSpace(token) && Contains(answer, token)))
        {
            return false;
        }

        return evalCase.ExpectedCitation switch
        {
            ExpectedCitation.OneC => Contains(answer, "[1С]") || Contains(answer, "[1C]"),
            ExpectedCitation.GeoPulseDb => Contains(answer, "[БД GeoPulse]"),
            ExpectedCitation.FieldHeading => ContainsFieldHeadingCitation(answer),
            ExpectedCitation.Refusal => ContainsRefusal(evalCase, answer),
            _ => false
        };
    }

    private static bool ContainsFieldHeadingCitation(string answer)
    {
        var index = 0;
        while (index < answer.Length)
        {
            var open = answer.IndexOf('[', index);
            if (open < 0)
            {
                return false;
            }

            var close = answer.IndexOf(']', open + 1);
            if (close < 0)
            {
                return false;
            }

            var inner = answer[(open + 1)..close];
            var slash = inner.IndexOf('/');
            if (slash > 0 && slash < inner.Length - 1 && !inner.Contains('['))
            {
                return true;
            }

            index = close + 1;
        }

        return false;
    }

    private static bool ContainsRefusal(GoldenCase evalCase, string answer)
    {
        if (!string.IsNullOrWhiteSpace(evalCase.RefusalPhrase) && Contains(answer, evalCase.RefusalPhrase))
        {
            return true;
        }

        return RefusalMarkers.Any(marker => Contains(answer, marker));
    }

    private static bool Contains(string? value, string token) =>
        value is not null && value.Contains(token, StringComparison.OrdinalIgnoreCase);
}
