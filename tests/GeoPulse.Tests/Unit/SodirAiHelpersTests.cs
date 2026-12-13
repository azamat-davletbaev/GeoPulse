using System.Text.Json;

namespace GeoPulse.Tests.Unit;

/// <summary>
/// Юнит-тесты классификатора SODIR-событий, детерминированного PointId Qdrant
/// и чанкера текста для RAG.
/// </summary>
public sealed class SodirAiHelpersTests
{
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
}
