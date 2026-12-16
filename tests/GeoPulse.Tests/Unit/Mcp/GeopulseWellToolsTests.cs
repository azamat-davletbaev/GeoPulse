namespace GeoPulse.Tests.Unit.Mcp;

/// <summary>Юнит-тесты инструмента get_wells_by_field (Volve и SODIR, разбивка, пустой результат).</summary>
public sealed class GeopulseWellToolsTests
{
    private static GeopulseWellTools CreateTool(IWellRepository wells, ISodirWellboreRepository sodir)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => wells);
        services.AddScoped(_ => sodir);
        var provider = services.BuildServiceProvider();
        return new GeopulseWellTools(provider.GetRequiredService<IServiceScopeFactory>());
    }

    [Fact]
    public async Task Auto_VolveField_BreaksDownByType()
    {
        var wells = new FakeWellRepository(new[]
        {
            new Well { Id = 1, NpdWellBoreCode = 5001, Name = "15/9-F-1", Field = "VOLVE", Type = "OP" },
            new Well { Id = 2, NpdWellBoreCode = 5002, Name = "15/9-F-2", Field = "VOLVE", Type = "OP" },
            new Well { Id = 3, NpdWellBoreCode = 5003, Name = "15/9-F-3", Field = "VOLVE", Type = "WI" }
        });
        var tool = CreateTool(wells, new FakeSodirWellboreRepository());

        var summary = await tool.GetWellsByFieldAsync("volve");

        Assert.Equal("volve", summary.Source);
        Assert.Equal(3, summary.TotalCount);
        Assert.Equal(2, summary.ByCategory["OP"]);
        Assert.Equal(1, summary.ByCategory["WI"]);
        Assert.Equal(3, summary.ByStatus["n/a"]);
        Assert.Equal(3, summary.ByOperator["n/a"]);
    }

    [Fact]
    public async Task Auto_SodirField_BreaksDownByStatusCategoryOperator()
    {
        var sodir = new FakeSodirWellboreRepository(new[]
        {
            new SodirWellbore { NpdWellBoreCode = 1, Field = "ALBUSKJELL", Operator = "Aker BP", Status = "Producing", Category = "development", Purpose = "PRODUCTION" },
            new SodirWellbore { NpdWellBoreCode = 2, Field = "ALBUSKJELL", Operator = "Aker BP", Status = "Producing", Category = "development", Purpose = "INJECTION" },
            new SodirWellbore { NpdWellBoreCode = 3, Field = "ALBUSKJELL", Operator = "Equinor", Status = "Suspended", Category = "exploration", Purpose = "WILDCAT" }
        });
        var tool = CreateTool(new FakeWellRepository(), sodir);

        var summary = await tool.GetWellsByFieldAsync("ALBUSKJELL", "sodir");

        Assert.Equal("sodir", summary.Source);
        Assert.Equal(3, summary.TotalCount);
        Assert.Equal(2, summary.ByStatus["Producing"]);
        Assert.Equal(1, summary.ByStatus["Suspended"]);
        Assert.Equal(2, summary.ByCategory["development"]);
        Assert.Equal(1, summary.ByCategory["exploration"]);
        Assert.Equal(2, summary.ByOperator["Aker BP"]);
        Assert.Equal(1, summary.ByOperator["Equinor"]);
    }

    [Fact]
    public async Task UnknownField_ReturnsEmptySummary()
    {
        var tool = CreateTool(new FakeWellRepository(), new FakeSodirWellboreRepository());

        var summary = await tool.GetWellsByFieldAsync("NOPE");

        Assert.Equal(0, summary.TotalCount);
        Assert.Empty(summary.ByStatus);
        Assert.Empty(summary.ByCategory);
    }

    [Fact]
    public async Task EmptyField_Throws()
    {
        var tool = CreateTool(new FakeWellRepository(), new FakeSodirWellboreRepository());

        await Assert.ThrowsAsync<ArgumentException>(() => tool.GetWellsByFieldAsync("   "));
    }
}
