namespace GeoPulse.Tests.Unit;

/// <summary>
/// Юнит-тесты ForecastService: гибридный прогноз (Арпс+ВНФ + CatBoost/ONNX) на среднесуточном
/// дебите, правило остановленного фонда (нулевой базовый прогноз), монотонное затухание базового
/// фонда, расчёт по скважинам месторождения и явная дата отсечки истории.
/// </summary>
public sealed class ForecastServiceTests
{
    private const double FullMonthHrs = 720; // 30 суток работы

    private static MonthlyProduction Mp(
        int wellId, int year, int month, double oil, double water, double hrs = FullMonthHrs) =>
        new()
        {
            WellId = wellId,
            Year = year,
            Month = month,
            OilVolSum = oil,
            WaterVolSum = water,
            OnStreamHrsSum = hrs
        };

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
    public async Task ForecastAsync_SingleWell_RecursiveForecastUsesDailyRateAndHistory()
    {
        var monthly = Enumerable.Range(1, 8)
            .Select(m => Mp(1, 2016, m, 100 + 10 * m, 10 + 2 * m))
            .ToList();
        var service = Create(
            new FakeMonthlyProductionReader(monthly),
            new FakeWellRepository(new[] { OpWell(1) }),
            _ => 1f,
            _ => 0.5f,
            out var oilModel,
            out var wcModel);

        var result = await service.ForecastAsync(1, ForecastService.ModeCurrent);

        Assert.NotNull(result.Boundary);
        Assert.Equal(2016, result.Boundary!.Year);
        Assert.Equal(8, result.Boundary.Month);
        Assert.False(result.IsStopped);
        Assert.Equal(ForecastService.Horizon, result.Forecast.Count);
        Assert.Equal(ForecastService.Horizon, oilModel.Calls.Count);
        Assert.Equal(ForecastService.Horizon, wcModel.Calls.Count);

        // Шаг 1: лаг — суточный дебит последнего месяца (180 м³ / 30 сут = 6 м³/сут).
        Assert.Equal(6f, oilModel.Calls[0][0], 3);
        // Обводнённость последнего месяца: вода/(нефть+вода) = 26/206.
        Assert.Equal(26f / 206f, oilModel.Calls[0][4], 3);
        // Накопленная нефть за 8 месяцев = 110+...+180 = 1160 м³.
        Assert.Equal(1160f, oilModel.Calls[0][9], 1);

        // Монотонное затухание: прогноз не превышает последний фактический дебит.
        Assert.All(result.Forecast, p => Assert.Equal(6.0, p.Oil, 3));
        Assert.All(result.Forecast, p => Assert.Equal(6.0, p.Water, 3));
        Assert.Equal(9, result.Forecast[0].Month);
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
            _ => 0f,
            _ => 0.5f,
            out _,
            out _);

        var result = await service.ForecastAsync(1, ForecastService.ModeCurrent);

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
            monthly.Add(Mp(2, 2016, m, 100 + 10 * m, 20));
        }
        var service = Create(
            new FakeMonthlyProductionReader(monthly),
            new FakeWellRepository(new[] { OpWell(1), OpWell(2) }),
            _ => 1f,
            _ => 0.5f,
            out _,
            out _);

        var result = await service.ForecastAsync(null, ForecastService.ModeCurrent);

        Assert.Equal(ForecastService.Horizon, result.Forecast.Count);
        // Обе скважины активны, коэффициент падения 1.0: по 6 м³/сут каждая → 12 м³/сут суммарно.
        Assert.All(result.Forecast, p => Assert.Equal(12.0, p.Oil, 3));
        Assert.All(result.Forecast, p => Assert.Equal(12.0, p.Water, 3));
        Assert.Equal(8, result.Actual.Count);
    }

    [Fact]
    public async Task ForecastAsync_Field_ExcludesWellsStoppedEarlier()
    {
        // Скважина 2 закончилась в 2016-06 (раньше границы месторождения 2016-08) — базовый прогноз 0.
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
            _ => 1f,
            _ => 0.5f,
            out _,
            out _);

        var result = await service.ForecastAsync(null, ForecastService.ModeCurrent);

        // Активна только скважина 1: 6 м³/сут (коэффициент 1.0); скважина 2 остановлена → 0.
        Assert.All(result.Forecast, p => Assert.Equal(6.0, p.Oil, 3));
        Assert.Equal(8, result.Boundary!.Month);
    }

    [Fact]
    public async Task ForecastAsync_StoppedWellInCurrentMode_ReturnsZeroForecast()
    {
        // Добыча до 2016-06, затем три месяца простоя (0) — фонд остановлен.
        var monthly = Enumerable.Range(1, 6)
            .Select(m => Mp(1, 2016, m, 100 + 10 * m, 10))
            .ToList();
        for (var m = 7; m <= 9; m++)
        {
            monthly.Add(Mp(1, 2016, m, 0, 0, hrs: 0));
        }
        var service = Create(
            new FakeMonthlyProductionReader(monthly),
            new FakeWellRepository(new[] { OpWell(1) }),
            _ => 100f,
            _ => 0.5f,
            out _,
            out _);

        var result = await service.ForecastAsync(1, ForecastService.ModeCurrent);

        Assert.True(result.IsStopped);
        Assert.Equal(ForecastService.Horizon, result.Forecast.Count);
        Assert.All(result.Forecast, p => Assert.Equal(0.0, p.Oil));
        // Оба прогноза дают 0: серия Арпса заполняется нулями, а не пропадает с графика.
        Assert.Equal(ForecastService.Horizon, result.ArpsWor.Series.Count);
        Assert.All(result.ArpsWor.Series, p => Assert.Equal(0.0, p.OilRate));
        Assert.All(result.ArpsWor.Series, p => Assert.Equal(0.0, p.WaterRate));
        Assert.Equal(9, result.Boundary!.Month);
    }

    [Fact]
    public async Task ForecastAsync_Field_ShutdownMonth_ZeroesForecastAndBringsFactToZero()
    {
        // Поле работало до 2016-08, в 2016-09 отработало лишь 200 ч из 1440 (месяц остановки):
        // фонд остановлен — оба прогноза 0, факт доведён нулями до конца квартала.
        var monthly = new List<MonthlyProduction>();
        for (var m = 1; m <= 8; m++)
        {
            monthly.Add(Mp(1, 2016, m, 100 + 10 * m, 20));
            monthly.Add(Mp(2, 2016, m, 100 + 10 * m, 20));
        }
        monthly.Add(Mp(1, 2016, 9, 500, 50, hrs: 200));
        var service = Create(
            new FakeMonthlyProductionReader(monthly),
            new FakeWellRepository(new[] { OpWell(1), OpWell(2) }),
            _ => 1f,
            _ => 0.5f,
            out _,
            out _);

        var result = await service.ForecastAsync(null, ForecastService.ModeCurrent);

        Assert.True(result.IsStopped);
        Assert.Equal("2016-09", result.CutoffDate);
        // Линия факта доходит до нуля: 9 фактических месяцев + 3 месяца простоя.
        Assert.Equal(9 + ForecastService.ShutdownTailMonths, result.Actual.Count);
        Assert.All(result.Actual.Skip(9), p => Assert.Equal(0.0, p.Oil));
        Assert.All(result.Forecast, p => Assert.Equal(0.0, p.Oil));
        Assert.All(result.ArpsWor.Series, p => Assert.Equal(0.0, p.OilRate));
        Assert.Equal(0.0, result.ArpsWor.RemainingReserves);
        Assert.Null(result.ArpsWor.EconomicLimit);
    }

    [Fact]
    public async Task ForecastAsync_ArpsSeriesCoversExactlySixMonthsAndReservesGoToEconomicLimit()
    {
        // Прогноз на графике — ровно 6 месяцев, а ОИЗ считается до экономического предела:
        // CumOilAtCutoff + RemainingReserves = EconomicCumOil (та же точка, что на графике ВНФ).
        var monthly = Enumerable.Range(1, 18)
            .Select(m => Mp(1, 2015 + ((m - 1) / 12), ((m - 1) % 12) + 1, 3000 - 40 * m, 300 + 30 * m))
            .ToList();
        var service = Create(
            new FakeMonthlyProductionReader(monthly),
            new FakeWellRepository(new[] { OpWell(1) }),
            _ => 1f,
            _ => 0.5f,
            out _,
            out _);

        var result = await service.ForecastAsync(1, ForecastService.ModeCurrent);

        Assert.False(result.IsStopped);
        Assert.Equal(ForecastService.Horizon, result.ArpsWor.Series.Count);
        Assert.NotNull(result.ArpsWor.EconomicCumOil);
        Assert.Equal(
            result.ArpsWor.CumOilAtCutoff + result.ArpsWor.RemainingReserves!.Value,
            result.ArpsWor.EconomicCumOil!.Value,
            2);
        Assert.Equal(result.WorChart.EconomicCumOil, result.ArpsWor.EconomicCumOil);
        // Границы автоподбора участка тренда ВНФ отдаются клиенту для подсветки точек.
        Assert.NotNull(result.WorChart.TrendStartCumOil);
        Assert.NotNull(result.WorChart.TrendEndCumOil);
        Assert.True(result.WorChart.TrendEndCumOil >= result.WorChart.TrendStartCumOil);
    }

    [Fact]
    public async Task ForecastAsync_ExplicitTrendWindows_ResolvedAndReturnedForSliders()
    {
        // 24 месяца истории; ползунки передают месяцы "yyyy-MM" — сервис переводит их в индексы
        // и возвращает фактические границы окон, чтобы ползунки встали на выбранный участок.
        var monthly = Enumerable.Range(1, 24)
            .Select(m => Mp(1, 2015 + ((m - 1) / 12), ((m - 1) % 12) + 1, 3000 - 40 * m, 300 + 30 * m))
            .ToList();
        var service = Create(
            new FakeMonthlyProductionReader(monthly),
            new FakeWellRepository(new[] { OpWell(1) }),
            _ => 1f,
            _ => 0.5f,
            out _,
            out _);

        var result = await service.ForecastAsync(
            1,
            ForecastService.ModeCurrent,
            arpsStart: "2015-04",
            arpsEnd: "2015-09",
            worStart: "2015-06",
            worEnd: "2016-06");

        Assert.Equal("2015-04", result.ArpsWor.ArpsWindowStart);
        Assert.Equal("2015-09", result.ArpsWor.ArpsWindowEnd);
        Assert.Equal(6, result.ArpsWor.ArpsWindowMonths);
        Assert.Equal("2015-06", result.WorChart.TrendStartMonth);
        Assert.Equal("2016-06", result.WorChart.TrendEndMonth);
        // Точки ВНФ несут месяц — по нему интерфейс ищет границы участка тренда.
        Assert.All(result.WorChart.Actual, p => Assert.InRange(p.Month, 1, 12));
        Assert.Equal(2016, result.WorChart.Actual[^1].Year);
        Assert.Equal(12, result.WorChart.Actual[^1].Month);
    }

    [Fact]
    public async Task ForecastAsync_ExplicitCutoff_RespectsBoundary()
    {
        var monthly = Enumerable.Range(1, 8)
            .Select(m => Mp(1, 2016, m, 100 + 10 * m, 10))
            .ToList();
        var service = Create(
            new FakeMonthlyProductionReader(monthly),
            new FakeWellRepository(new[] { OpWell(1) }),
            _ => 100f,
            _ => 0.5f,
            out _,
            out _);

        var result = await service.ForecastAsync(1, ForecastService.ModeRetro, cutoffDate: "2016-04");

        Assert.Equal(4, result.Boundary!.Month);
        Assert.Equal("2016-04", result.CutoffDate);
        Assert.Equal(4, result.Actual.Count);      // факт 2016-01..04
        Assert.Equal(4, result.Validation.Count);  // факт после отсечки 2016-05..08
    }

    [Fact]
    public async Task ForecastAsync_DoesNotAllowBaseOilGrowth()
    {
        // Модель «хочет» роста на 5% в месяц — монотонное затухание не даёт базовому фонду расти.
        var monthly = Enumerable.Range(1, 8)
            .Select(m => Mp(1, 2016, m, 100 + 10 * m, 10))
            .ToList();
        var service = Create(
            new FakeMonthlyProductionReader(monthly),
            new FakeWellRepository(new[] { OpWell(1) }),
            _ => 1.05f,
            _ => 0.5f,
            out _,
            out _);

        var result = await service.ForecastAsync(1, ForecastService.ModeCurrent);

        for (var i = 1; i < result.Forecast.Count; i++)
        {
            Assert.True(result.Forecast[i].Oil <= result.Forecast[i - 1].Oil + 1e-6);
        }
        // Последний фактический дебит 6 м³/сут — выше него прогноз не поднимается.
        Assert.All(result.Forecast, p => Assert.Equal(6.0, p.Oil, 3));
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

    [Fact]
    public async Task ForecastAsync_Field_ActualIsSumOfWellDailyRatesNotTotalOverHours()
    {
        // Скважина 1 работает полный месяц (720 ч, 180 м³ = 6 м³/сут), скважина 2 — половину
        // (360 ч, 300 м³ = 20 м³/сут). Дебит поля — сумма по скважинам, 26 м³/сут; деление валовой
        // нефти на суммарные часы работы дало бы 480/(1080/24) = 10,7 м³/сут (занижение в 2,4 раза).
        var monthly = new List<MonthlyProduction>();
        for (var m = 1; m <= 8; m++)
        {
            monthly.Add(Mp(1, 2016, m, 180, 20));
            monthly.Add(Mp(2, 2016, m, 300, 40, hrs: 360));
        }
        var service = Create(
            new FakeMonthlyProductionReader(monthly),
            new FakeWellRepository(new[] { OpWell(1), OpWell(2) }),
            _ => 1f,
            _ => 0.5f,
            out _,
            out _);

        var result = await service.ForecastAsync(null, ForecastService.ModeCurrent);

        // Нефть: 6 + 20 = 26 м³/сут. Вода: 20/30 + 40/15 = 3,33 м³/сут.
        Assert.All(result.Actual, p => Assert.Equal(26.0, p.Oil, 3));
        Assert.All(result.Actual, p => Assert.Equal(20.0 / 30.0 + 40.0 / 15.0, p.Water, 3));
    }

    [Fact]
    public async Task ForecastAsync_Field_MlAccuracyUsesSameRateMetricAsFact()
    {
        // Обе скважины дают по 6 м³/сут; модель не меняет дебит (коэффициент 1.0). На валидационном
        // окне прогноз совпадает с фактом только если факт поля тоже считается суммой дебитов.
        var monthly = new List<MonthlyProduction>();
        for (var m = 1; m <= 12; m++)
        {
            monthly.Add(Mp(1, 2016, m, 180, 20));
            monthly.Add(Mp(2, 2016, m, 180, 20));
        }
        var service = Create(
            new FakeMonthlyProductionReader(monthly),
            new FakeWellRepository(new[] { OpWell(1), OpWell(2) }),
            _ => 1f,
            _ => 0.5f,
            out _,
            out _);

        var result = await service.ForecastAsync(null, ForecastService.ModeRetro, cutoffDate: "2016-08");

        Assert.Equal(4, result.Validation.Count);   // валидация 2016-09..12
        Assert.NotNull(result.MlAccuracy);
        Assert.Equal(0.0, result.MlAccuracy!.Mae!.Value, 3);
        Assert.Equal(0.0, result.MlAccuracy.Mape!.Value, 3);
    }

    [Fact]
    public async Task ForecastAsync_WaterCutIsCappedByBaseCeiling()
    {
        // Модель обводнённости «хочет» 99,9 %; при восстановлении q_w = q_o·wc/(1−wc) это ×999 к нефти.
        // Фактическая обводнённость 50 % — значит прогнозная ограничена 92 % (×11,5), а не взрывается.
        var monthly = Enumerable.Range(1, 8)
            .Select(m => Mp(1, 2016, m, 100, 100))
            .ToList();
        var service = Create(
            new FakeMonthlyProductionReader(monthly),
            new FakeWellRepository(new[] { OpWell(1) }),
            _ => 1f,
            _ => 0.999f,
            out _,
            out _);

        var result = await service.ForecastAsync(1, ForecastService.ModeCurrent);

        var wcCeiling = ForecastService.BaseWaterCutCeiling;
        foreach (var p in result.Forecast)
        {
            var waterCut = p.Water / (p.Oil + p.Water);
            Assert.True(waterCut <= wcCeiling + 1e-9, $"wc={waterCut} выше потолка {wcCeiling}");
        }
        Assert.All(result.Forecast, p => Assert.True(p.Water <= p.Oil * wcCeiling / (1 - wcCeiling) + 1e-6));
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