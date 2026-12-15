using System.Text.Json;

namespace GeoPulse.Tests.Unit;

/// <summary>
/// Юнит-тесты классификатора SODIR-событий, детерминированного PointId Qdrant
/// и чанкера текста для RAG.
/// </summary>
public sealed class SodirAiHelpersTests
{
    [Fact]
    public void EmbeddingOptions_DefaultToMultilingualBgeM3With1024Dimensions()
    {
        var options = new AiEmbeddingOptions();

        Assert.Equal("bge-m3", options.Model);
        Assert.Equal(1024, options.Dimensions);
    }

    [Fact]
    public void Classifier_RecognizesAllSodirEventTypes()
    {
        var wellbore = JsonSerializer.Serialize(
            new SodirWellboreEvent { Data = new SodirWellboreData { NpdidWellbore = 6612, WellboreName = "1/3-A-1 H" } },
            MessagingJson.Options);
        var monthly = JsonSerializer.Serialize(
            new SodirFieldProductionMonthlyEvent
            {
                Data = new SodirFieldProductionMonthlyData { NpdidInformationCarrier = 43437, Year = 1979, Month = 5 }
            },
            MessagingJson.Options);
        var description = JsonSerializer.Serialize(
            new SodirFieldDescriptionEvent
            {
                Data = new SodirFieldDescriptionData { FieldName = "ALBUSKJELL", Heading = "Reservoir", Text = "x" }
            },
            MessagingJson.Options);

        Assert.Equal(SodirMessageKind.Wellbore, SodirEventClassifier.Classify(wellbore).Kind);
        Assert.Equal(SodirMessageKind.FieldProductionMonthly, SodirEventClassifier.Classify(monthly).Kind);
        Assert.Equal(SodirMessageKind.FieldDescription, SodirEventClassifier.Classify(description).Kind);
    }

    [Fact]
    public void Classifier_RoutesBrokenAndUnknownEventsToDlq()
    {
        Assert.Equal(DlqReasons.EmptyMessage, SodirEventClassifier.Classify("  ").Error);
        Assert.Equal(DlqReasons.Malformed, SodirEventClassifier.Classify("{not json").Error);

        var unknown = "{\"eventType\":\"sodir.unknown\",\"schemaVersion\":1,\"data\":{}}";
        var classified = SodirEventClassifier.Classify(unknown);
        Assert.Equal(SodirMessageKind.Invalid, classified.Kind);
        Assert.Equal(DlqReasons.UnknownEventTypeFor("sodir.unknown"), classified.Error);
    }

    [Fact]
    public void DeterministicPointId_IsStableAndDistinct()
    {
        var a = DeterministicPointId.FromString("43437:Reservoir:0");
        var b = DeterministicPointId.FromString("43437:Reservoir:0");
        var c = DeterministicPointId.FromString("43437:Reservoir:1");

        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
    }

    [Fact]
    public void TextChunker_SplitsRespectingMaxCharsAndPreservesWords()
    {
        var text = string.Join(' ', Enumerable.Repeat("reservoir", 500));
        var chunks = TextChunker.Split(text, maxChars: 200, overlapChars: 20);

        Assert.True(chunks.Count > 1);
        Assert.All(chunks, chunk => Assert.True(chunk.Length <= 200, $"chunk too long: {chunk.Length}"));
        Assert.Equal("reservoir", chunks[0].Split(' ')[0]);
    }

    [Fact]
    public void TextChunker_ReturnsEmptyForBlankText()
    {
        Assert.Empty(TextChunker.Split("   "));
    }

    [Fact]
    public void Classifier_RecognizesFieldLicenceFormationAndReportEvents()
    {
        var field = JsonSerializer.Serialize(
            new SodirFieldEvent { Data = new SodirFieldData { NpdidField = 43437, FieldName = "ALBUSKJELL" } },
            MessagingJson.Options);
        var licence = JsonSerializer.Serialize(
            new SodirLicenceEvent { Data = new SodirLicenceData { NpdidLicence = 20756, Name = "001" } },
            MessagingJson.Options);
        var formationTop = JsonSerializer.Serialize(
            new SodirWellboreFormationTopEvent
            {
                Data = new SodirWellboreFormationTopData { NpdWellBoreCode = 145, UnitName = "NORDLAND GP" }
            },
            MessagingJson.Options);
        var report = JsonSerializer.Serialize(
            new ReportDocumentEvent
            {
                Data = new ReportDocumentData
                {
                    SourceType = "well_summary",
                    SourceRef = "well_summary:15_9-F-3/Well Summary F-3.pdf:0",
                    Content = "Narrative text"
                }
            },
            MessagingJson.Options);

        var fieldEvent = SodirEventClassifier.Classify(field);
        var licenceEvent = SodirEventClassifier.Classify(licence);
        var topEvent = SodirEventClassifier.Classify(formationTop);
        var reportEvent = SodirEventClassifier.Classify(report);

        Assert.Equal(SodirMessageKind.Field, fieldEvent.Kind);
        Assert.Equal(43437, fieldEvent.Field!.NpdidField);
        Assert.Equal(SodirMessageKind.Licence, licenceEvent.Kind);
        Assert.Equal(20756, licenceEvent.Licence!.NpdidLicence);
        Assert.Equal(SodirMessageKind.WellboreFormationTop, topEvent.Kind);
        Assert.Equal("NORDLAND GP", topEvent.FormationTop!.UnitName);
        Assert.Equal(SodirMessageKind.ReportDocument, reportEvent.Kind);
        Assert.Equal("well_summary", reportEvent.ReportDocument!.SourceType);
    }
}
