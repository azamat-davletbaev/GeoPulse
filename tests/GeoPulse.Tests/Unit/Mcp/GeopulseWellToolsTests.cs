namespace GeoPulse.Tests.Unit.Mcp;

/// <summary>Юнит-тесты инструмента get_wells_by_field (Volve и SODIR, разбивка, пустой результат).</summary>
public sealed class GeopulseWellToolsTests
{
    private static GeopulseWellTools CreateTool(
        IWellRepository wells,
        ISodirWellboreRepository sodir,
        IWellTrajectoryRepository? trajectories = null)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => wells);
        services.AddScoped(_ => sodir);
        services.AddScoped(_ => trajectories ?? new FakeWellTrajectoryRepository());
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

    [Fact]
    public async Task ListVolveWells_ReturnsAllWellsWithCodesTypesAndStatus()
    {
        var wells = new FakeWellRepository(new[]
        {
            new Well { Id = 2, NpdWellBoreCode = 5002, Name = "15/9-F-2", Field = "VOLVE", Type = "WI" },
            new Well { Id = 1, NpdWellBoreCode = 5001, Name = "15/9-F-1", Field = "VOLVE", Type = "OP" }
        });
        var tool = CreateTool(wells, new FakeSodirWellboreRepository());

        var result = await tool.ListVolveWellsAsync();

        Assert.Equal(2, result.Count);
        Assert.Equal(5001, result[0].NpdWellBoreCode);
        Assert.Equal(1, result[0].WellId);
        Assert.Equal("15/9-F-1", result[0].Name);
        Assert.Equal("VOLVE", result[0].Field);
        Assert.Equal("OP", result[0].Type);
        Assert.Equal("producing", result[0].Status);
        Assert.Equal(5002, result[1].NpdWellBoreCode);
        Assert.Equal("WI", result[1].Type);
        Assert.Equal("injection", result[1].Status);
    }

    [Fact]
    public async Task GetWellTrajectorySummary_ReturnsMaxMetricsAndSurfaceBottomCoordinates()
    {
        var wells = new FakeWellRepository(new[]
        {
            new Well { Id = 3, NpdWellBoreCode = 5351, Name = "15/9-F-14", Field = "VOLVE", Type = "OP" }
        });
        var trajectories = new FakeWellTrajectoryRepository(new[]
        {
            new WellTrajectory { Md = 100, Tvd = 90, Inclination = 10, Azimuth = 45, Easting = 434000, Northing = 6477000 },
            new WellTrajectory { Md = 2500, Tvd = 2100, Inclination = 62, Azimuth = 120, Easting = 436500, Northing = 6479000 },
            new WellTrajectory { Md = 1800, Tvd = 1600, Inclination = 40, Azimuth = 90, Easting = 435500, Northing = 6478000 }
        });
        var tool = CreateTool(wells, new FakeSodirWellboreRepository(), trajectories);

        var summary = await tool.GetWellTrajectorySummaryAsync(5351);

        Assert.Equal(3, summary.WellId);
        Assert.Equal(5351, summary.NpdWellBoreCode);
        Assert.Equal("15/9-F-14", summary.WellName);
        Assert.Equal("VOLVE", summary.Field);
        Assert.Equal(3, summary.PointCount);
        Assert.Equal(2500, summary.MaxMd);
        Assert.Equal(2100, summary.MaxTvd);
        Assert.Equal(62, summary.MaxInclination);
        Assert.NotNull(summary.Surface);
        Assert.NotNull(summary.Bottom);

        var expectedSurface = CoordinateTransform.Ed50Utm31ToWgs84(434000, 6477000);
        var expectedBottom = CoordinateTransform.Ed50Utm31ToWgs84(436500, 6479000);
        Assert.Equal(expectedSurface.Latitude, summary.Surface!.Latitude, 6);
        Assert.Equal(expectedSurface.Longitude, summary.Surface.Longitude, 6);
        Assert.Equal(expectedBottom.Latitude, summary.Bottom!.Latitude, 6);
        Assert.Equal(expectedBottom.Longitude, summary.Bottom.Longitude, 6);
        Assert.Equal("15/9-F-14", summary.MapTarget);
        Assert.Equal("3", summary.ForecastTarget);
    }

    [Fact]
    public async Task GetWellTrajectorySummary_WithoutTrajectory_ReturnsEmptySummary()
    {
        var wells = new FakeWellRepository(new[]
        {
            new Well { Id = 4, NpdWellBoreCode = 5693, Name = "15/9-F-4", Field = "VOLVE", Type = "WI" }
        });
        var tool = CreateTool(wells, new FakeSodirWellboreRepository(), new FakeWellTrajectoryRepository());

        var summary = await tool.GetWellTrajectorySummaryAsync(5693);

        Assert.Equal(0, summary.PointCount);
        Assert.Null(summary.MaxMd);
        Assert.Null(summary.Surface);
        Assert.Null(summary.Bottom);
    }

    [Fact]
    public async Task GetWellTrajectorySummary_UnknownWellOrInvalidCode_Throws()
    {
        var tool = CreateTool(new FakeWellRepository(), new FakeSodirWellboreRepository());

        await Assert.ThrowsAsync<ArgumentException>(() => tool.GetWellTrajectorySummaryAsync(9999));
        await Assert.ThrowsAsync<ArgumentException>(() => tool.GetWellTrajectorySummaryAsync(0));
    }
}
