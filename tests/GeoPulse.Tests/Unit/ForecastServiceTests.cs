namespace GeoPulse.Tests.Unit;

/// <summary>
/// Юнит-тесты ForecastService: парный рекурсивный прогноз (нефть + вода) с фейковыми
/// моделями и читателем аналитики. Проверяют корректность вектора признаков на каждом
/// шаге рекурсии, динамическое обновление истории (water_cut_lag_1 по прогнозным данным),
/// зажим отрицательной нефти и суммирование по скважинам для месторождения.
/// </summary>
public sealed class ForecastServiceTests
{
    private static MonthlyProduction Mp(int wellId, int year, int month, double oil, double water, int days = 30) =>
        new() { WellId = wellId, Year = year, Month = month, OilVolSum = oil, WaterVolSum = water, DaysCount = days };

    private static Well OpWell(int id) =>
        new() { Id = id, NpdWellBoreCode = 5000 + id, Name = $"well-{id}", Field = "VOLVE", Type = "OP" };

    private static Well InjectorWell(int id) =>
        new() { Id = id, NpdWellBoreCode = 5000 + id, Name = $"inj-{id}", Field = "VOLVE", Type = "WI" };

    private static ForecastService Create(
        IMonthlyProductionReader reader,
        IWellRepository wells,
        Func<float[], float> oil,
        Func<float[], float> wc,
        out FakeModel oilModel,
        out FakeModel wcModel)
    {
        oilModel = new FakeModel(oil);
        wcModel = new FakeModel(wc);
        return new ForecastService(reader, wells, oilModel, wcModel, new ForecastMetrics());
    }

    [Fact]
    public async Task ForecastAsync_SingleWell_RecursiveForecastUpdatesHistoryDynamically()
    {
        var monthly = new List<MonthlyProduction>
        {
            Mp(1, 2016, 1, 100, 10), Mp(1, 2016, 2, 110, 12), Mp(1, 2016, 3, 120, 14),
            Mp(1, 2016, 4, 130, 16), Mp(1, 2016, 5, 140, 18), Mp(1, 2016, 6, 150, 20),
            Mp(1, 2016, 7, 160, 22), Mp(1, 2016, 8, 170, 24)
        };
        var service = Create(
            new FakeMonthlyProductionReader(monthly),
            new FakeWellRepository(new[] { OpWell(1) }),
            _ => 100f,
            _ => 0.5f,
            out var oilModel,
            out var wcModel);

        var result = await service.ForecastAsync(1);

        Assert.NotNull(result.Boundary);
        Assert.Equal(2016, result.Boundary!.Year);
        Assert.Equal(8, result.Boundary.Month);
        Assert.Equal(ForecastService.Horizon, result.Forecast.Count);
        Assert.Equal(ForecastService.Horizon, oilModel.Calls.Count);
        Assert.Equal(ForecastService.Horizon, wcModel.Calls.Count);

        // Шаг 1: лаги от фактического хвоста.
        Assert.Equal(170f, oilModel.Calls[0][0], 3);
        Assert.Equal(24f / 194f, oilModel.Calls[0][4], 3);

        // Шаг 2: история обновилась предсказанными oil=100, water=100.
        Assert.Equal(100f, oilModel.Calls[1][0], 3);
        Assert.Equal(0.5f, oilModel.Calls[1][4], 3);

        Assert.All(result.Forecast, p => Assert.Equal(100.0, p.Oil, 3));
        Assert.All(result.Forecast, p => Assert.Equal(100.0, p.Water, 3));
        Assert.Equal(9, result.Forecast[0].Month);
        Assert.Equal(2017, result.Forecast[4].Year);
        Assert.Equal(1, result.Forecast[4].Month);
    }

    [Fact]
    public async Task ForecastAsync_ClampsNegativeOilAndDerivesWater()
    {
        var monthly = Enumerable.Range(1, 8)
            .Select(m => Mp(1, 2016, m, 100 + 10 * m, 20))
            .ToList();
        var service = Create(
            new FakeMonthlyProductionReader(monthly),
            new FakeWellRepository(new[] { OpWell(1) }),
            _ => -50f,
            _ => 0.5f,
            out _,
            out _);

        var result = await service.ForecastAsync(1);

        Assert.All(result.Forecast, p => Assert.Equal(0.0, p.Oil));
        Assert.All(result.Forecast, p => Assert.Equal(0.0, p.Water));
    }

    [Fact]
    public async Task ForecastAsync_Field_SumsActiveWellsByMonth()
    {
        var monthly = new List<MonthlyProduction>();
        for (var m = 1; m <= 8; m++)
        {
            monthly.Add(Mp(1, 2016, m, 100 + 10 * m, 20));
            monthly.Add(Mp(2, 2016, m, 200 + 10 * m, 30));
        }
        var service = Create(
            new FakeMonthlyProductionReader(monthly),
            new FakeWellRepository(new[] { OpWell(1), OpWell(2) }),
            _ => 100f,
            _ => 0.5f,
            out _,
            out _);

        var result = await service.ForecastAsync(null);

        Assert.Equal(ForecastService.Horizon, result.Forecast.Count);
        // Обе скважины активны на границе месторождения: сумма по месяцам.
        Assert.All(result.Forecast, p => Assert.Equal(200.0, p.Oil, 3));
        Assert.All(result.Forecast, p => Assert.Equal(200.0, p.Water, 3));
        Assert.Equal(8, result.Actual.Count);
    }

    [Fact]
    public async Task ForecastAsync_Field_ExcludesWellsStoppedEarlier()
    {
        // Скважина 2 закончилась в 2016-06 (раньше границы месторождения 2016-08).
        var monthly = new List<MonthlyProduction>();
        for (var m = 1; m <= 8; m++)
        {
            monthly.Add(Mp(1, 2016, m, 100 + 10 * m, 20));
        }
        for (var m = 1; m <= 6; m++)
        {
            monthly.Add(Mp(2, 2016, m, 200 + 10 * m, 30));
        }
        var service = Create(
            new FakeMonthlyProductionReader(monthly),
            new FakeWellRepository(new[] { OpWell(1), OpWell(2) }),
            _ => 100f,
            _ => 0.5f,
            out _,
            out _);

        var result = await service.ForecastAsync(null);

        Assert.All(result.Forecast, p => Assert.Equal(100.0, p.Oil, 3));
        Assert.Equal(8, result.Boundary!.Month);
    }

    [Fact]
    public async Task ForecastAsync_Injector_ReturnsEmptyForecast()
    {
        var monthly = Enumerable.Range(1, 8)
            .Select(m => Mp(9, 2016, m, 0, 100))
            .ToList();
        var service = Create(
            new FakeMonthlyProductionReader(monthly),
            new FakeWellRepository(new[] { InjectorWell(9) }),
            _ => 100f,
            _ => 0.5f,
            out _,
            out _);

        var result = await service.ForecastAsync(9);

        Assert.Empty(result.Forecast);
        Assert.Null(result.Boundary);
    }

    [Fact]
    public void IsAvailable_RequiresBothModels()
    {
        var reader = new FakeMonthlyProductionReader();
        var wells = new FakeWellRepository(new[] { OpWell(1) });
        var oil = new FakeModel(_ => 1f);
        var unavailable = new UnavailableModel();

        Assert.False(new ForecastService(reader, wells, unavailable, oil, new ForecastMetrics()).IsAvailable);
        Assert.False(new ForecastService(reader, wells, oil, unavailable, new ForecastMetrics()).IsAvailable);
        Assert.True(new ForecastService(reader, wells, oil, oil, new ForecastMetrics()).IsAvailable);
    }

    private sealed class FakeModel : IForecastModel
    {
        private readonly Func<float[], float> _predict;

        public FakeModel(Func<float[], float> predict) => _predict = predict;

        public List<float[]> Calls { get; } = new();

        public bool IsAvailable => true;

        public float Predict(ReadOnlyMemory<float> features)
        {
            var arr = features.ToArray();
            Calls.Add(arr);
            return _predict(arr);
        }
    }

    private sealed class UnavailableModel : IForecastModel
    {
        public bool IsAvailable => false;

        public float Predict(ReadOnlyMemory<float> features) => throw new NotSupportedException();
    }
}

