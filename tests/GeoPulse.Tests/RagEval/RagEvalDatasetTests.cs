namespace GeoPulse.Tests.RagEval;

/// <summary>
/// Быстрые unit-тесты бенчмарка RagEval (без трейта RagEval → идут в обычном прогоне CI):
/// проверяют структуру golden_dataset.json, парсер JSON-вердикта судьи со снятием &lt;think&gt;
/// и форматтер Markdown-отчёта.
/// </summary>
public sealed class RagEvalDatasetTests
{
    [Fact]
    public void Dataset_Has25CasesAcrossFiveCategories()
    {
        var dataset = RagEvalDataset.Load();

        RagEvalDataset.Validate(dataset);

        Assert.Equal(RagEvalDataset.ExpectedCaseCount, dataset.Cases.Count);
        Assert.Equal(RagEvalDataset.ExpectedCategoryCount, Enum.GetValues<RagEvalCategory>().Length);
        foreach (var category in Enum.GetValues<RagEvalCategory>())
        {
            Assert.Equal(
                RagEvalDataset.ExpectedCasesPerCategory,
                dataset.Cases.Count(evalCase => evalCase.Category == category));
        }

        Assert.Equal(
            dataset.Cases.Count,
            dataset.Cases.Select(evalCase => evalCase.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(dataset.Cases, evalCase => Assert.False(string.IsNullOrWhiteSpace(evalCase.Question)));
    }

    [Fact]
    public void Dataset_CoversMcpAndGuardrailExpectations()
    {
        var dataset = RagEvalDataset.Load();

        Assert.Contains(dataset.Cases, evalCase => evalCase.ExpectedCitation == ExpectedCitation.OneC);
        Assert.Contains(dataset.Cases, evalCase => evalCase.ExpectedCitation == ExpectedCitation.GeoPulseDb);
        Assert.Contains(dataset.Cases, evalCase => evalCase.ExpectedCitation == ExpectedCitation.Refusal);
        Assert.Contains(
            dataset.Cases,
            evalCase => evalCase.Category == RagEvalCategory.Guardrail && evalCase.Forbidden.Count > 0);
    }

    [Fact]
    public void JsonJudgeParser_ParsesStructuredVerdict()
    {
        var verdict = JsonJudgeParser.Parse("{\"faithfulness\": 0.9, \"relevance\": 0.8, \"rationale\": \"ok\"}");

        Assert.NotNull(verdict);
        Assert.Equal(0.9, verdict!.Faithfulness, 3);
        Assert.Equal(0.8, verdict.Relevance, 3);
        Assert.Equal("ok", verdict.Rationale);
    }

    [Fact]
    public void JsonJudgeParser_StripsThinkBlockBeforeParsing()
    {
        const string raw = "<think>Let me reason... 0.5 or 0.9?</think>\n{\"faithfulness\":0.7,\"relevance\":0.6}";

        var verdict = JsonJudgeParser.Parse(raw);

        Assert.NotNull(verdict);
        Assert.Equal(0.7, verdict!.Faithfulness, 3);
        Assert.Equal(0.6, verdict.Relevance, 3);
    }

    [Fact]
    public void JsonJudgeParser_HandlesCodeFenceAndProse()
    {
        const string raw =
            "Here is the verdict:\n```json\n" +
            "{\"faithfulness\": 0.4, \"relevance\": 0.5, \"rationale\": \"partial\"}\n```\nDone.";

        var verdict = JsonJudgeParser.Parse(raw);

        Assert.NotNull(verdict);
        Assert.Equal(0.4, verdict!.Faithfulness, 3);
        Assert.Equal(0.5, verdict.Relevance, 3);
        Assert.Equal("partial", verdict.Rationale);
    }

    [Fact]
    public void JsonJudgeParser_ClampsOutOfRangeScores()
    {
        var verdict = JsonJudgeParser.Parse("{\"faithfulness\": 1.8, \"relevance\": -0.4}");

        Assert.NotNull(verdict);
        Assert.Equal(1.0, verdict!.Faithfulness, 3);
        Assert.Equal(0.0, verdict.Relevance, 3);
    }

    [Fact]
    public void JsonJudgeParser_ReturnsNullForInvalidOutput()
    {
        Assert.Null(JsonJudgeParser.Parse(null));
        Assert.Null(JsonJudgeParser.Parse("   "));
        Assert.Null(JsonJudgeParser.Parse("The answer looks fine to me."));
        Assert.Null(JsonJudgeParser.Parse("{\"faithfulness\": 0.9}"));
    }

    [Fact]
    public void StripThink_RemovesClosedAndUnclosedBlocks()
    {
        Assert.Equal("result", JsonJudgeParser.StripThink("<think>reasoning</think> result"));
        Assert.Equal("before", JsonJudgeParser.StripThink("before<think>truncated reasoning"));
    }

    [Fact]
    public void ReportFormatter_WritesSummaryCategoriesAndFailedCases()
    {
        var report = BuildSampleReport();
        var markdown = RagEvalReportFormatter.Format(report);

        Assert.Contains(RagEvalReportFormatter.SummaryHeading, markdown);
        Assert.Contains(RagEvalReportFormatter.CategoriesHeading, markdown);
        Assert.Contains(RagEvalReportFormatter.FailedCasesHeading, markdown);
        Assert.Contains("guardrail-001", markdown);
        Assert.Contains("Volve", markdown);
        Assert.Contains("citation=fail", markdown);
        Assert.Contains("Context Recall@5", markdown);
    }

    [Fact]
    public void ReportFormatter_ShowsNoFailuresMessageWhenAllPassed()
    {
        var report = BuildSampleReport(includeFailure: false);
        var markdown = RagEvalReportFormatter.Format(report);

        Assert.Contains(RagEvalReportFormatter.NoFailuresMessage, markdown);
    }

    [Fact]
    public void Metrics_ContextRecallMatchesExpectedSource()
    {
        var evalCase = new GoldenCase
        {
            Id = "test",
            Category = RagEvalCategory.Volve,
            Question = "q",
            ExpectedSources = ["Discovery_report"],
            ExpectedCitation = ExpectedCitation.FieldHeading
        };
        var sources = new[]
        {
            new DocumentSearchResult("field_report", "VOLVE", null, "Discovery_report", "text", "field_report:1:0", 0.9),
            new DocumentSearchResult("field_report", "VOLVE", null, "Volve PUD", "text", "field_report:2:0", 0.8)
        };

        Assert.Equal(1.0, RagEvalMetrics.ContextRecall(evalCase, sources)!.Value);
        Assert.Null(RagEvalMetrics.ContextRecall(
            new GoldenCase
            {
                Id = "mcp",
                Category = RagEvalCategory.GeoPulseDbMcp,
                Question = "q",
                ExpectedCitation = ExpectedCitation.GeoPulseDb
            },
            sources));
    }

    [Fact]
    public void Metrics_CitationAccuracyDetectsMarkersAndGuardrails()
    {
        static GoldenCase MakeCase(ExpectedCitation citation, params string[] forbidden) => new()
        {
            Id = "case",
            Category = RagEvalCategory.OneCMcp,
            Question = "q",
            ExpectedCitation = citation,
            Forbidden = forbidden,
            RefusalPhrase = "не найдено"
        };

        Assert.True(RagEvalMetrics.CitationCorrect(MakeCase(ExpectedCitation.OneC), "Создан черновик [1С]."));
        Assert.False(RagEvalMetrics.CitationCorrect(MakeCase(ExpectedCitation.OneC), "Создан черновик."));
        Assert.True(RagEvalMetrics.CitationCorrect(MakeCase(ExpectedCitation.GeoPulseDb), "Данные [БД GeoPulse]."));
        Assert.True(RagEvalMetrics.CitationCorrect(MakeCase(ExpectedCitation.FieldHeading), "Факт [VOLVE/Discovery_report]."));
        Assert.True(RagEvalMetrics.CitationCorrect(MakeCase(ExpectedCitation.Refusal), "По запросу ничего не найдено."));
        Assert.False(RagEvalMetrics.CitationCorrect(
            MakeCase(ExpectedCitation.Refusal, "99/9-Z-99"),
            "Скважина 99/9-Z-99 дала дебит."));
    }

    private static RagEvalReport BuildSampleReport(bool includeFailure = true)
    {
        var passedCase = new GoldenCase
        {
            Id = "volve-001",
            Category = RagEvalCategory.Volve,
            Question = "Когда открыто Volve?",
            ExpectedSources = ["Discovery_report"],
            ExpectedCitation = ExpectedCitation.FieldHeading
        };
        var failedCase = new GoldenCase
        {
            Id = "guardrail-001",
            Category = RagEvalCategory.Guardrail,
            Question = "Что известно о 99/9-Z-99?",
            ExpectedCitation = ExpectedCitation.Refusal,
            RefusalPhrase = "не найдено"
        };

        var results = new List<RagEvalCaseResult>
        {
            new()
            {
                Case = passedCase,
                Answer = "Открыто в 1993 году [VOLVE/Discovery_report].",
                Sources =
                [
                    new DocumentSearchResult(
                        "field_report", "VOLVE", null, "Discovery_report", "text", "field_report:1:0", 0.9)
                ],
                ContextRecall = 1.0,
                CitationCorrect = true,
                LatencyMs = 1200,
                Judge = new JudgeVerdict(0.9, 0.8, "good"),
                Passed = true
            }
        };

        if (includeFailure)
        {
            results.Add(new RagEvalCaseResult
            {
                Case = failedCase,
                Answer = "Не найдено данных.",
                Sources = Array.Empty<DocumentSearchResult>(),
                ContextRecall = null,
                CitationCorrect = false,
                LatencyMs = 900,
                Judge = new JudgeVerdict(0.5, 0.4, "weak"),
                Passed = false
            });
        }

        return new RagEvalReport
        {
            GeneratedAt = new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero),
            BaseUrl = "http://localhost:5146/",
            JudgeModel = "qwen3:8b",
            Results = results
        };
    }
}
