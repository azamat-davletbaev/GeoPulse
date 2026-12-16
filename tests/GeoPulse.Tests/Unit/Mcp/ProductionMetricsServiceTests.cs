namespace GeoPulse.Tests.Unit.Mcp;

/// <summary>Юнит-тесты адаптера метрик добычи (Volve через IMonthlyProductionReader, SODIR через ISodirProductionReader).</summary>
public sealed class ProductionMetricsServiceTests
{
    private sealed class FakeSodirProductionReader : ISodirProductionReader
    {
        private readonly IReadOnlyList<SodirFieldMonthly> _rows;

        public FakeSodirProductionReader(IEnumerable<SodirFieldMonthly> rows) => _rows = rows.ToList();

        public Task<IReadOnlyList<SodirFieldMonthly>> GetMonthlyAsync(
            string field,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(_rows);
    }

    [Fact]
    public async Task VolveWell_AggregatesCumulativeWaterCutAndActivePeriod()
    {
        var monthly = new[]
        {
            new MonthlyProduction { WellId = 1, Year = 2016, Month = 1, OilVolSum = 100, GasVolSum = 1000, WaterVolSum = 50, OnStreamHrsSum = 720 },
            new MonthlyProduction { WellId = 1, Year = 2016, Month = 2, OilVolSum = 80, GasVolSum = 800, WaterVolSum = 70, OnStreamHrsSum = 720 },
            new MonthlyProduction { WellId = 1, Year = 2016, Month = 3, OilVolSum = 0, GasVolSum = 0, WaterVolSum = 0, OnStreamHrsSum = 0 }
        };
        var service = new ProductionMetricsService(
            new FakeMonthlyProductionReader(monthly),
            new FakeSodirProductionReader(Array.Empty<SodirFieldMonthly>()));

        var metrics = await service.GetVolveWellMetricsAsync(1, "15/9-F-1");

        Assert.NotNull(metrics);
        Assert.Equal("volve-well", metrics!.Kind);
        Assert.Equal(180, metrics.CumOil, 3);
        Assert.Equal(1800, metrics.CumGas, 3);
        Assert.Equal(120, metrics.CumWater, 3);
        Assert.Equal(120.0 / 300.0, metrics.WaterCut, 4);
        Assert.Equal("2016-01", metrics.FirstMonth);
        Assert.Equal("2016-02", metrics.LastMonth);
        Assert.Equal(2, metrics.ActiveMonths);
        Assert.Equal(3, metrics.Monthly.Count);
    }

    [Fact]
    public async Task VolveWell_NoData_ReturnsNull()
    {
        var service = new ProductionMetricsService(
            new FakeMonthlyProductionReader(),
            new FakeSodirProductionReader(Array.Empty<SodirFieldMonthly>()));

        Assert.Null(await service.GetVolveWellMetricsAsync(99, "none"));
    }

    [Fact]
    public async Task SodirField_AggregatesMonthly()
    {
        var rows = new[]
        {
            new SodirFieldMonthly(2020, 1, 1.5, 2.0, 0.5, 1.5),
            new SodirFieldMonthly(2020, 2, 1.0, 1.0, 1.0, 1.0)
        };
        var service = new ProductionMetricsService(
            new FakeMonthlyProductionReader(),
            new FakeSodirProductionReader(rows));

        var metrics = await service.GetSodirFieldMetricsAsync("ALBUSKJELL");

        Assert.NotNull(metrics);
        Assert.Equal("sodir-field", metrics!.Kind);
        Assert.Equal(2.5, metrics.CumOil, 6);
        Assert.Equal(3.0, metrics.CumGas, 6);
        Assert.Equal(1.5, metrics.CumWater, 6);
        Assert.Equal(1.5 / 4.0, metrics.WaterCut, 4);
        Assert.Equal("2020-01", metrics.FirstMonth);
        Assert.Equal("2020-02", metrics.LastMonth);
        Assert.Equal(2, metrics.ActiveMonths);
    }
}
