namespace GeoPulse.Tests.Unit;

/// <summary>
/// Юнит-тесты детерминированного расчёта ArpsWorCalculator: аппроксимация ВНФ в
/// полулогарифмических координатах (метод Назарова–Сипачёва), подбор кривой падения
/// Арпса и расчёт остаточных извлекаемых запасов (ОИЗ) до экономического предела.
/// </summary>
public sealed class ArpsWorCalculatorTests
{
    private const double FullMonthHrs = 720; // 30 суток работы

    [Fact]
    public void Calculate_FitsWorInSemilogCoordinates()
    {
        // Синтетика: текущий ВНФ = exp(A + B·Qн.нак), нефть по 100 м³/мес, вода подобрана точно.
        // Ордината характеристики вытеснения — текущий ВНФ (q_в/q_н), а не накопленное отношение.
        const double a = 0.0;
        const double b = 0.001;
        var months = new List<WellMonth>();
        for (var i = 0; i < 12; i++)
        {
            const double oil = 100;
            var cumOil = (i + 1) * 100.0;
            var water = oil * Math.Exp(a + b * cumOil);
            months.Add(new WellMonth(2016, i + 1, oil, water, FullMonthHrs));
        }

        var result = ArpsWorCalculator.Calculate(months);

        Assert.True(result.TrendAvailable);
        Assert.NotNull(result.Wor);
        Assert.Equal(a, result.Wor!.InterceptA, 3);
        Assert.Equal(b, result.Wor.SlopeB, 6);
        Assert.Equal(0.98, result.Wor.EconomicWaterCut, 6);
    }

    [Fact]
    public void Calculate_AnchorsWorAtCutoffSoWaterRateIsContinuous()
    {
        // Регрессия на «провал воды»: накопленный ВНФ за всю историю заметно ниже текущего,
        // потому что в начале добычи воды почти не было. Прогноз обязан стартовать с фактического
        // текущего ВНФ на отсечке, а не с накопленного отношения Qв.нак/Qн.нак.
        var months = new List<WellMonth>();
        for (var i = 0; i < 12; i++)
        {
            var oilRate = 1000.0 * Math.Exp(-0.02 * i); // м³/сут
            var wor = 1.0 + 0.5 * i;                    // текущий ВНФ: 1.0 … 6.5
            var oil = oilRate * 30.0;                   // валовая нефть за 30 суток
            months.Add(new WellMonth(2015 + (i / 12), (i % 12) + 1, oil, oil * wor, FullMonthHrs));
        }

        var last = months[^1];
        var lastWor = last.Water / last.Oil;
        var lastWc = lastWor / (1.0 + lastWor);

        var result = ArpsWorCalculator.Calculate(months);

        Assert.True(result.TrendAvailable);
        // На границе отсечки ВНФ совпадает с фактом; дальше только растёт вместе с Qн.нак.
        Assert.True(result.Series[0].WaterCut >= lastWc - 1e-6);
        Assert.InRange(result.Series[0].WaterCut, lastWc - 1e-6, 0.98);
        // Дебит воды первого месяца близок к последнему фактическому (без вертикального провала).
        Assert.True(result.Series[0].WaterRate > 0.9 * last.Water / 30.0);
    }

    [Fact]
    public void Calculate_FitsExponentialArpsDecline()
    {
        // Синтетика: q(t) = 100·e^(−0.05·t), b→0 (экспоненциальное падение).
        const double qi = 100.0;
        const double decline = 0.05;
        var months = new List<WellMonth>();
        for (var i = 0; i < 12; i++)
        {
            var q = qi * Math.Exp(-decline * i);
            months.Add(new WellMonth(2016, i + 1, q * 30, q * 30 * 0.1, FullMonthHrs));
        }

        var result = ArpsWorCalculator.Calculate(months);

        Assert.True(result.TrendAvailable);
        Assert.NotNull(result.Arps);
        Assert.Equal(decline, result.Arps!.DiMonthly, 3);
        Assert.Equal(0.0, result.Arps.B, 2);
        Assert.Equal(qi, result.Arps.Qi, 0);
        Assert.True(result.Arps.DiAnnual > result.Arps.DiMonthly);
    }

    [Fact]
    public void Calculate_RemainingReservesStopsAtEconomicLimit()
    {
        // Экспоненциальное падение с 100 м³/сут до предела 5 м³/сут (~60 месяцев).
        var months = new List<WellMonth>();
        for (var i = 0; i < 12; i++)
        {
            var q = 100.0 * Math.Exp(-0.05 * i);
            months.Add(new WellMonth(2016, i + 1, q * 30, q * 30 * 0.2, FullMonthHrs));
        }

        var result = ArpsWorCalculator.Calculate(months);

        Assert.True(result.TrendAvailable);
        Assert.NotNull(result.EconomicLimit);
        Assert.NotNull(result.RemainingReserves);
        Assert.True(result.RemainingReserves > 0);
        Assert.False(result.Series.Count == 0);
    }

    [Fact]
    public void Calculate_UsesStableWindowAndIgnoresDowntimeMonths()
    {
        // 12 стабильных месяцев (720 ч) + 2 месяца простоя (100 ч) — окно тренда берётся по стабильным.
        var months = new List<WellMonth>();
        for (var i = 0; i < 12; i++)
        {
            months.Add(new WellMonth(2015, i + 1, 3000, 500, FullMonthHrs));
        }

        months.Add(new WellMonth(2016, 1, 900, 150, 100));
        months.Add(new WellMonth(2016, 2, 400, 120, 100));

        var result = ArpsWorCalculator.Calculate(months);

        Assert.True(result.TrendAvailable);
        Assert.NotNull(result.Arps);
        Assert.NotNull(result.Wor);
    }

    [Fact]
    public void Calculate_SelectsWorTrendWindowWithBestFitAndPositiveSlope()
    {
        // Синтетика: 20 месяцев, текущий ВНФ = exp(A + B·Qн.нак); последние 10 месяцев — строго
        // прямолинейный участок, ранняя история с «полкой» ВНФ (искривление).
        const double a = -0.5;
        const double b = 0.002;
        var months = new List<WellMonth>();
        for (var i = 0; i < 20; i++)
        {
            const double oil = 1000;
            var cumOil = (i + 1) * oil;
            // Первые 10 месяцев текущий ВНФ стоит на месте (искривление тренда), дальше — точная прямая.
            var worValue = i < 10 ? Math.Exp(a + b * 1000.0) : Math.Exp(a + b * cumOil);
            months.Add(new WellMonth(2015 + (i / 12), (i % 12) + 1, oil, oil * worValue, FullMonthHrs));
        }

        var result = ArpsWorCalculator.Calculate(months);

        Assert.True(result.TrendAvailable);
        Assert.NotNull(result.Wor);
        var wor = result.Wor!;
        Assert.True(wor.SlopeB > 0);
        Assert.InRange(wor.RSquared, 0.99, 1.0);
        Assert.InRange(wor.TrendMonths, ArpsWorCalculator.MinWorTrendMonths, ArpsWorCalculator.MaxWorTrendMonths);
        Assert.Equal(wor.TrendMonths, (int)Math.Round((wor.TrendEndCumOil - wor.TrendStartCumOil) / 1000) + 1);
        Assert.Equal(20 * 1000.0, wor.TrendEndCumOil, 2);
        Assert.True(wor.TrendStartCumOil > 0);
    }

    [Fact]
    public void Calculate_EconomicCumOilMatchesRemainingReservesAndCutoff()
    {
        // ОИЗ и точка экономического предела на графике ВНФ считаются от одной величины:
        // CumOilAtCutoff + RemainingReserves = EconomicCumOil.
        var months = new List<WellMonth>();
        for (var i = 0; i < 18; i++)
        {
            var q = 100.0 * Math.Exp(-0.03 * i);
            months.Add(new WellMonth(2015 + (i / 12), (i % 12) + 1, q * 30, q * 30 * (0.1 + 0.02 * i), FullMonthHrs));
        }

        var result = ArpsWorCalculator.Calculate(months);

        Assert.True(result.TrendAvailable);
        Assert.NotNull(result.EconomicCumOil);
        Assert.NotNull(result.RemainingReserves);
        Assert.Equal(result.CumOilAtCutoff + result.RemainingReserves!.Value, result.EconomicCumOil!.Value, 2);
        Assert.True(result.EconomicCumOil > result.CumOilAtCutoff);
    }

    [Fact]
    public void Calculate_UsesExplicitOilRateForAggregatedFieldSeries()
    {
        // Агрегат месторождения: валовая нефть одной скважины за 1440 ч дала бы 100 м³/сут,
        // но явный суммарный дебит двух скважин — 220 м³/сут (с падением 3 % в месяц).
        var months = new List<WellMonth>();
        for (var i = 0; i < 12; i++)
        {
            var q = 220.0 * Math.Exp(-0.03 * i);
            months.Add(new WellMonth(2015 + (i / 12), (i % 12) + 1, q * 30, q * 30 * 0.5, 1440, q));
        }

        var result = ArpsWorCalculator.Calculate(months);

        Assert.True(result.TrendAvailable);
        Assert.NotNull(result.Arps);
        Assert.Equal(0.03, result.Arps!.DiMonthly, 3);
        // Кривая Арпса идёт от явного дебита (≈ 220·e^(−0.36) = 154 м³/сут), а не от 100 м³/сут.
        Assert.InRange(result.Series[0].OilRate, 150.0, 160.0);
        // Накопленная нефть по-прежнему считается по валовым объёмам.
        Assert.True(result.CumOilAtCutoff > 30_000);
    }

    [Fact]
    public void Calculate_UsesExplicitArpsWindowFromSlider()
    {
        // Первые 6 месяцев — резкое падение, последние 6 — пологий участок. Явное окно с ползунка
        // должно аппроксимироваться только по нему, а не по всей доступной истории.
        var months = new List<WellMonth>();
        for (var i = 0; i < 12; i++)
        {
            var q = i < 6
                ? 100.0 * Math.Exp(-0.20 * i)
                : 100.0 * Math.Exp(-0.20 * 5) * Math.Exp(-0.01 * (i - 5));
            months.Add(new WellMonth(2016, i + 1, q * 30, q * 30 * 0.2, FullMonthHrs));
        }

        var auto = ArpsWorCalculator.Calculate(months);
        var manual = ArpsWorCalculator.Calculate(months, arpsWindow: new TrendWindow(6, 11));

        Assert.True(auto.TrendAvailable);
        Assert.Equal(new TrendWindow(0, 11), auto.ArpsWindow);
        Assert.True(manual.TrendAvailable);
        Assert.Equal(new TrendWindow(6, 11), manual.ArpsWindow);
        // Параметры падения пересчитаны по выбранному окну.
        Assert.NotEqual(auto.Arps!.DiMonthly, manual.Arps!.DiMonthly);
    }

    [Fact]
    public void Calculate_UsesExplicitWorTrendWindowFromSlider()
    {
        // Точная характеристика вытеснения на всей истории: регрессия по явному участку должна
        // воспроизвести те же A и B, а границы участка — вернуться клиенту для ползунка.
        const double a = -0.5;
        const double b = 0.002;
        var months = new List<WellMonth>();
        for (var i = 0; i < 20; i++)
        {
            const double oil = 1000;
            var cumOil = (i + 1) * oil;
            months.Add(new WellMonth(
                2015 + (i / 12), (i % 12) + 1, oil, oil * Math.Exp(a + b * cumOil), FullMonthHrs));
        }

        var result = ArpsWorCalculator.Calculate(months, worWindow: new TrendWindow(4, 13));

        Assert.True(result.TrendAvailable);
        Assert.NotNull(result.Wor);
        Assert.Equal(new TrendWindow(4, 13), result.WorWindow);
        Assert.Equal(a, result.Wor!.InterceptA, 3);
        Assert.Equal(b, result.Wor.SlopeB, 6);
        Assert.Equal(10, result.Wor.TrendMonths);
        Assert.Equal(5 * 1000.0, result.Wor.TrendStartCumOil, 2);
        Assert.Equal(14 * 1000.0, result.Wor.TrendEndCumOil, 2);
        Assert.InRange(result.Wor.RSquared, 0.99, 1.0);
        // Точки ВНФ несут месяц — интерфейс сопоставляет ползунок с точками по нему.
        Assert.Equal(2015, result.WorSamples[0].Year);
        Assert.Equal(1, result.WorSamples[0].Month);
    }

    [Fact]
    public void Calculate_DegenerateExplicitArpsWindowFallsBackToAuto()
    {
        // Окно из одного месяца не даёт аппроксимации — калькулятор откатывается к автоподбору,
        // чтобы график не оставался без кривой падения.
        var months = new List<WellMonth>();
        for (var i = 0; i < 12; i++)
        {
            var q = 100.0 * Math.Exp(-0.02 * i);
            months.Add(new WellMonth(2016, i + 1, q * 30, q * 30 * 0.2, FullMonthHrs));
        }

        var auto = ArpsWorCalculator.Calculate(months);
        var degenerate = ArpsWorCalculator.Calculate(months, arpsWindow: new TrendWindow(10, 10));

        Assert.True(degenerate.TrendAvailable);
        Assert.Equal(auto.ArpsWindow, degenerate.ArpsWindow);
        Assert.Equal(auto.Arps!.DiMonthly, degenerate.Arps!.DiMonthly);
    }

    [Fact]
    public void Calculate_ReturnsTrendUnavailableForTooShortHistory()
    {
        var months = new List<WellMonth>
        {
            new(2016, 1, 3000, 500, FullMonthHrs),
            new(2016, 2, 2800, 600, FullMonthHrs)
        };

        var result = ArpsWorCalculator.Calculate(months);

        Assert.False(result.TrendAvailable);
        Assert.Null(result.Arps);
        Assert.Empty(result.Series);
    }
}