namespace GeoPulse.Tests.Unit.Mcp;

/// <summary>
/// Юнит-тесты каталоговых инструментов SODIR: get_sodir_fields_summary и
/// get_sodir_licences_summary возвращают агрегаты порта и ограничивают списки 15 элементами.
/// </summary>
public sealed class GeopulseCatalogToolsTests
{
    private static GeopulseCatalogTools CreateTool(ISodirCatalogReader reader)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => reader);
        var provider = services.BuildServiceProvider();
        return new GeopulseCatalogTools(provider.GetRequiredService<IServiceScopeFactory>());
    }

    [Fact]
    public async Task GetSodirFieldsSummary_ReturnsAggregatesAndCapsTopFieldsAt15()
    {
        var top = Enumerable.Range(1, 20)
            .Select(index => new SodirFieldSummaryItem(
                index,
                $"FIELD-{index:D2}",
                "North Sea",
                "Producing",
                "Equinor Energy AS",
                "OIL"))
            .ToList();
        var fields = new SodirFieldsSummary(
            142,
            new Dictionary<string, int>
            {
                ["North Sea"] = 108,
                ["Norwegian Sea"] = 31,
                ["Barents Sea"] = 3
            },
            103,
            29,
            10,
            top);
        var tool = CreateTool(new FakeSodirCatalogReader(fields: fields));

        var summary = await tool.GetSodirFieldsSummaryAsync();

        Assert.Equal(142, summary.TotalCount);
        Assert.Equal(108, summary.ByMainArea["North Sea"]);
        Assert.Equal(31, summary.ByMainArea["Norwegian Sea"]);
        Assert.Equal(3, summary.ByMainArea["Barents Sea"]);
        Assert.Equal(103, summary.ProducingCount);
        Assert.Equal(29, summary.ShutInCount);
        Assert.Equal(10, summary.OtherStatusCount);
        Assert.Equal(GeopulseCatalogTools.MaxListItems, summary.TopFields.Count);
        Assert.Equal("FIELD-01", summary.TopFields[0].FieldName);
        Assert.Equal("FIELD-15", summary.TopFields[^1].FieldName);
    }

    [Fact]
    public async Task GetSodirLicencesSummary_ReturnsActiveCountsAndCapsListAt15()
    {
        var licences = Enumerable.Range(1, 20)
            .Select(index => new SodirLicenceSummaryItem(
                index,
                $"{index:D3}",
                index % 2 == 0 ? "ACTIVE" : "INACTIVE",
                "North Sea",
                "INITIAL",
                "Equinor Energy AS"))
            .ToList();
        var summary = new SodirLicencesSummary(
            1813,
            534,
            1279,
            new Dictionary<string, int>
            {
                ["North Sea"] = 1011,
                ["Norwegian Sea"] = 573,
                ["Barents Sea"] = 220
            },
            new[] { new SodirLicenceOperatorCount("Equinor Energy AS", 120) },
            new[] { new SodirLicenceOperatorCount("Equinor Energy AS", 80) },
            licences);
        var tool = CreateTool(new FakeSodirCatalogReader(licences: summary));

        var result = await tool.GetSodirLicencesSummaryAsync();

        Assert.Equal(1813, result.TotalCount);
        Assert.Equal(534, result.ActiveCount);
        Assert.Equal(1279, result.InactiveCount);
        Assert.Equal(1011, result.ByMainArea["North Sea"]);
        Assert.Equal("Equinor Energy AS", Assert.Single(result.TopOperators).Operator);
        Assert.Equal("Equinor Energy AS", Assert.Single(result.TopActiveOperators).Operator);
        Assert.Equal(GeopulseCatalogTools.MaxListItems, result.Licences.Count);
        Assert.Equal("001", result.Licences[0].Name);
    }

    [Fact]
    public async Task EmptyCatalog_ReturnsEmptySummaries()
    {
        var tool = CreateTool(new FakeSodirCatalogReader());

        var fields = await tool.GetSodirFieldsSummaryAsync();
        var licences = await tool.GetSodirLicencesSummaryAsync();

        Assert.Equal(0, fields.TotalCount);
        Assert.Empty(fields.TopFields);
        Assert.Equal(0, licences.TotalCount);
        Assert.Empty(licences.Licences);
    }
}
