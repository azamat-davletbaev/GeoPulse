namespace GeoPulse.Tests.Unit;

/// <summary>
/// Фильтр Qdrant по payload <c>field_name</c>: keyword-match в Qdrant регистрозависим, поэтому
/// «Volve» из UI обязан находить отчёты Volve с <c>field_name = "VOLVE"</c>, а документы чужого
/// месторождения (например, «BRAGE») в выдачу попадать не должны.
/// </summary>
public sealed class QdrantFieldFilterTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_WhenFieldNameEmpty_ReturnsNull(string? fieldName)
    {
        Assert.Null(QdrantFieldFilter.Create(fieldName));
    }

    [Fact]
    public void Create_WhenMixedCase_MatchesPayloadFieldNameInAnyCase()
    {
        var filter = QdrantFieldFilter.Create("  Volve ");

        Assert.NotNull(filter);
        var condition = Assert.Single(filter!.Must);
        Assert.Equal(QdrantFieldFilter.PayloadKey, condition.Field.Key);

        var keywords = condition.Field.Match.Keywords.Strings;
        Assert.Contains("VOLVE", keywords);
        Assert.Contains("Volve", keywords);
        Assert.DoesNotContain("BRAGE", keywords);
    }

    [Fact]
    public void Create_WhenUppercase_KeepsExactPayloadValue()
    {
        var filter = QdrantFieldFilter.Create("ALBUSKJELL");

        Assert.NotNull(filter);
        var condition = Assert.Single(filter!.Must);
        var keywords = condition.Field.Match.Keywords.Strings;

        Assert.Contains("ALBUSKJELL", keywords);
        Assert.Equal(2, keywords.Count);
    }

    [Fact]
    public void Create_WhenLowercase_AddsUppercaseVariantForStoredValues()
    {
        var filter = QdrantFieldFilter.Create("volve");

        Assert.NotNull(filter);
        var condition = Assert.Single(filter!.Must);
        var keywords = condition.Field.Match.Keywords.Strings;

        Assert.Contains("VOLVE", keywords);
        Assert.Contains("volve", keywords);
    }
}
