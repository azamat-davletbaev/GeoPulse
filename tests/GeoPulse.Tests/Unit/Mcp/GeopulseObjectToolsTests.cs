namespace GeoPulse.Tests.Unit.Mcp;

/// <summary>
/// Юнит-тесты инструментов карточек объектов SODIR: get_wellbore_info (ствол по имени/коду НПД)
/// и get_licence_info (лицензия по имени с префиксом PL/без и по коду НПД, плюс связанные поля).
/// </summary>
public sealed class GeopulseObjectToolsTests
{
    private static GeopulseObjectTools CreateTool(ISodirWellboreReader wellbores, ISodirLicenceReader licences)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => wellbores);
        services.AddScoped(_ => licences);
        var provider = services.BuildServiceProvider();
        return new GeopulseObjectTools(provider.GetRequiredService<IServiceScopeFactory>());
    }

    private static WellboreInfo BalderWellbore() => new(
        369,
        "25/11-8",
        "25/11-8",
        "BALDER",
        "25/11-1 Balder",
        "001",
        "Esso Exploration and Production Norway A/S",
        "APPRAISAL",
        "P&A",
        "OIL",
        "EXPLORATION",
        "exploration",
        77,
        1950,
        1950,
        "DYVI ALPHA",
        new DateOnly(1979, 9, 8),
        new DateOnly(1979, 10, 16),
        new[]
        {
            new WellboreFormationTop("INTRA BALDER FM SS", "FORMATION", "ROGALAND GP", 1675, 1677),
            new WellboreFormationTop("LISTA FM", "FORMATION", "ROGALAND GP", 1712, 1722)
        });

    private static LicenceInfo Licence1174S() => new(
        38723979,
        "1174 S",
        "TFO2022",
        "North sea",
        "ACTIVE",
        "YES OR PARTLY",
        new DateOnly(2023, 2, 17),
        new DateOnly(2030, 2, 17),
        430,
        430,
        "INITIAL",
        null,
        "Equinor Energy AS",
        2,
        new[] { "BALDER" },
        new[] { "25/11-1 Balder" },
        new[] { "16/4-14", "25/11-8" });

    [Fact]
    public async Task GetWellboreInfo_ByName_ReturnsRichCardWithTops()
    {
        var tool = CreateTool(new FakeSodirWellboreReader(new[] { BalderWellbore() }), new FakeSodirLicenceReader());

        var info = await tool.GetWellboreInfoAsync("25/11-8");

        Assert.Equal(369, info.NpdWellBoreCode);
        Assert.Equal("25/11-8", info.WellboreName);
        Assert.Equal("BALDER", info.Field);
        Assert.Equal("25/11-1 Balder", info.Discovery);
        Assert.Equal("001", info.ProductionLicence);
        Assert.Equal("Esso Exploration and Production Norway A/S", info.Operator);
        Assert.Equal("APPRAISAL", info.Status);
        Assert.Equal("P&A", info.Purpose);
        Assert.Equal("OIL", info.Content);
        Assert.Equal("EXPLORATION", info.WellType);
        Assert.Equal("exploration", info.Category);
        Assert.Equal(77, info.WaterDepth);
        Assert.Equal(1950, info.TotalDepthMd);
        Assert.Equal(1950, info.FinalVerticalDepthTvd);
        Assert.Equal("DYVI ALPHA", info.DrillingFacility);
        Assert.Equal(new DateOnly(1979, 9, 8), info.EntryDate);
        Assert.Equal(new DateOnly(1979, 10, 16), info.CompletionDate);
        Assert.Equal(2, info.FormationTops.Count);
        Assert.Equal("INTRA BALDER FM SS", info.FormationTops[0].Name);
        Assert.Equal(1675, info.FormationTops[0].TopDepth);
        Assert.Equal("ROGALAND GP", info.FormationTops[0].ParentName);
    }

    [Fact]
    public async Task GetWellboreInfo_TrimmedNameAndNumericCode_ResolveSameWellbore()
    {
        var tool = CreateTool(new FakeSodirWellboreReader(new[] { BalderWellbore() }), new FakeSodirLicenceReader());

        var byTrimmedName = await tool.GetWellboreInfoAsync("  25/11-8 ");
        var byCode = await tool.GetWellboreInfoAsync("369");

        Assert.Equal("25/11-8", byTrimmedName.WellboreName);
        Assert.Equal("25/11-8", byCode.WellboreName);
    }

    [Fact]
    public async Task GetWellboreInfo_UnknownWellbore_Throws()
    {
        var tool = CreateTool(new FakeSodirWellboreReader(new[] { BalderWellbore() }), new FakeSodirLicenceReader());

        var error = await Assert.ThrowsAsync<ArgumentException>(() => tool.GetWellboreInfoAsync("99/99-9"));
        Assert.Contains("99/99-9", error.Message);
    }

    [Fact]
    public async Task GetWellboreInfo_EmptyQuery_Throws()
    {
        var tool = CreateTool(new FakeSodirWellboreReader(), new FakeSodirLicenceReader());

        await Assert.ThrowsAsync<ArgumentException>(() => tool.GetWellboreInfoAsync("   "));
    }

    [Fact]
    public async Task GetLicenceInfo_ByNameAndPlPrefix_ReturnsLinkedObjects()
    {
        var tool = CreateTool(
            new FakeSodirWellboreReader(),
            new FakeSodirLicenceReader(new[] { Licence1174S() }));

        var byName = await tool.GetLicenceInfoAsync("1174 S");
        var byPlPrefix = await tool.GetLicenceInfoAsync("PL 1174 S");

        foreach (var info in new[] { byName, byPlPrefix })
        {
            Assert.Equal(38723979, info.NpdidLicence);
            Assert.Equal("1174 S", info.Name);
            Assert.Equal("TFO2022", info.LicensingActivityName);
            Assert.Equal("ACTIVE", info.Status);
            Assert.Equal("YES OR PARTLY", info.Stratigraphical);
            Assert.Equal(new DateOnly(2023, 2, 17), info.DateGranted);
            Assert.Equal(new DateOnly(2030, 2, 17), info.DateValidTo);
            Assert.Equal(430, info.OriginalArea);
            Assert.Equal(430, info.CurrentArea);
            Assert.Equal("INITIAL", info.PhaseCurrent);
            Assert.Equal("Equinor Energy AS", info.Operator);
            Assert.Equal(2, info.WellboreCount);
            Assert.Equal(new[] { "BALDER" }, info.Fields);
            Assert.Equal(new[] { "25/11-1 Balder" }, info.Discoveries);
            Assert.Equal(new[] { "16/4-14", "25/11-8" }, info.SampleWellbores);
        }
    }

    [Fact]
    public async Task GetLicenceInfo_ByNpdid_ReturnsCard()
    {
        var tool = CreateTool(
            new FakeSodirWellboreReader(),
            new FakeSodirLicenceReader(new[] { Licence1174S() }));

        var info = await tool.GetLicenceInfoAsync("38723979");

        Assert.Equal("1174 S", info.Name);
        Assert.Equal(2, info.WellboreCount);
    }

    [Fact]
    public async Task GetLicenceInfo_UnknownLicence_Throws()
    {
        var tool = CreateTool(
            new FakeSodirWellboreReader(),
            new FakeSodirLicenceReader(new[] { Licence1174S() }));

        var error = await Assert.ThrowsAsync<ArgumentException>(() => tool.GetLicenceInfoAsync("9999 X"));
        Assert.Contains("9999 X", error.Message);
    }

    [Fact]
    public async Task GetLicenceInfo_EmptyQuery_Throws()
    {
        var tool = CreateTool(new FakeSodirWellboreReader(), new FakeSodirLicenceReader());

        await Assert.ThrowsAsync<ArgumentException>(() => tool.GetLicenceInfoAsync(""));
    }
}
