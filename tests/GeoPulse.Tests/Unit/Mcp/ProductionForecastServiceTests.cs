namespace GeoPulse.Tests.Unit.Mcp;

/// <summary>Юнит-тесты адаптера прогноза: компактная сводка ОИЗ/темпа падения поверх ForecastService.</summary>
public sealed class ProductionForecastServiceTests
{
    private const double FullMonthHrs = 720;

    private sealed class FakeModel : IForecastModel
    {
        private readonly float _value;

        public FakeModel(float value) => _value = value;

        public bool IsAvailable => true;

        public float Predict(ReadOnlyMemory<float> features) => _value;
    }

    private sealed class UnavailableModel : IForecastModel
    {
        public bool IsAvailable => false;

        public float Predict(ReadOnlyMemory<float> features) => throw new NotSupportedException();
    }

    private static ProductionForecastService CreateAdapter(
        IMonthlyProductionReader reader,
        IWellRepository wells,
        IForecastModel oilModel,
        IForecastModel waterCutModel)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => new ForecastService(reader, wells, oilModel, waterCutModel, new ForecastMetrics()));
        var provider = services.BuildServiceProvider();
        return new ProductionForecastService(provider.GetRequiredService<IServiceScopeFactory>());
    }

    private static List<MonthlyProduction> DecliningHistory(int wellId)
    {
        return Enumerable.Range(1, 18)
            .Select(m => new MonthlyProduction
            {
                WellId = wellId,
                Year = 2015 + ((m - 1) / 12),
                Month = ((m - 1) % 12) + 1,
                OilVolSum = 3000 - 40 * m,
                WaterVolSum = 300 + 30 * m,
                OnStreamHrsSum = FullMonthHrs
            })
            .ToList();
    }

    [Fact]
    public async Task GetForecast_ReturnsCompactSummaryFromForecastService()
    {
        var wells = new FakeWellRepository(new[]
        {
            new Well { Id = 1, NpdWellBoreCode = 5001, Name = "15/9-F-1", Field = "VOLVE", Type = "OP" }
        });
        var adapter = CreateAdapter(
            new FakeMonthlyProductionReader(DecliningHistory(1)),
            wells,
            new FakeModel(1f),
            new FakeModel(0.5f));

        var summary = await adapter.GetForecastAsync(1, "current", cutoffDate: null);

        Assert.NotNull(summary);
        Assert.Equal(1, summary!.WellId);
        Assert.Equal("current", summary.Mode);
        Assert.False(summary.IsStopped);
        Assert.NotNull(summary.RemainingReserves);
        Assert.NotNull(summary.DeclineRateMonthly);
        Assert.NotNull(summary.CumOilAtCutoff);
    }

    [Fact]
    public async Task GetForecast_WhenModelsUnavailable_ReturnsNull()
    {
        var wells = new FakeWellRepository(new[]
        {
            new Well { Id = 1, NpdWellBoreCode = 5001, Name = "15/9-F-1", Field = "VOLVE", Type = "OP" }
        });
        var adapter = CreateAdapter(
            new FakeMonthlyProductionReader(DecliningHistory(1)),
            wells,
            new UnavailableModel(),
            new UnavailableModel());

        Assert.Null(await adapter.GetForecastAsync(1, "current", cutoffDate: null));
    }
}
