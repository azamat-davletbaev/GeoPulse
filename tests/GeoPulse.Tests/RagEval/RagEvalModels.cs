namespace GeoPulse.Tests.RagEval;

/// <summary>Категории golden-набора RagEval.</summary>
public enum RagEvalCategory
{
    Volve,
    Sodir,
    GeoPulseDbMcp,
    OneCMcp,
    Guardrail
}

/// <summary>Ожидаемый тип ссылки/заземления в ответе ассистента.</summary>
public enum ExpectedCitation
{
    /// <summary>Ссылка на документ вида [Field/Heading].</summary>
    FieldHeading,

    /// <summary>Ссылка на данные GeoPulse БД: [БД GeoPulse].</summary>
    GeoPulseDb,

    /// <summary>Ссылка на данные 1С: [1С].</summary>
    OneC,

    /// <summary>Отказ/пометка об отсутствии данных без выдумывания.</summary>
    Refusal
}

/// <summary>Один кейс golden-набора.</summary>
public sealed record GoldenCase
{
    public required string Id { get; init; }

    public required RagEvalCategory Category { get; init; }

    public required string Question { get; init; }

    public string? Field { get; init; }

    public IReadOnlyList<string> ExpectedSources { get; init; } = Array.Empty<string>();

    public ExpectedCitation ExpectedCitation { get; init; }

    public string? RefusalPhrase { get; init; }

    public IReadOnlyList<string> Forbidden { get; init; } = Array.Empty<string>();

    public string? Notes { get; init; }
}

/// <summary>Корневой объект golden_dataset.json.</summary>
public sealed record GoldenDataset
{
    public int Version { get; init; }

    public required IReadOnlyList<GoldenCase> Cases { get; init; }
}

/// <summary>Вердикт LLM-судьи по ответу (обе шкалы в диапазоне 0..1).</summary>
public sealed record JudgeVerdict(double Faithfulness, double Relevance, string? Rationale);

/// <summary>Результат оценки одного кейса.</summary>
public sealed record RagEvalCaseResult
{
    public required GoldenCase Case { get; init; }

    public required string Answer { get; init; }

    public required IReadOnlyList<DocumentSearchResult> Sources { get; init; }

    public double? ContextRecall { get; init; }

    public bool CitationCorrect { get; init; }

    public long LatencyMs { get; init; }

    public JudgeVerdict? Judge { get; init; }

    public string? Error { get; init; }

    public bool Passed { get; init; }
}

/// <summary>Итоговый отчёт прогона RagEval.</summary>
public sealed record RagEvalReport
{
    public required DateTimeOffset GeneratedAt { get; init; }

    public required string BaseUrl { get; init; }

    public required string JudgeModel { get; init; }

    public required IReadOnlyList<RagEvalCaseResult> Results { get; init; }
}
