namespace GeoPulse.Mcp.Ports
{
    /// <summary>Сводка по скважинам месторождения: счётчик и разбивка по статусу/категории/оператору.</summary>
    public sealed record WellFieldSummary(
        string Field,
        string Source,
        int TotalCount,
        IReadOnlyDictionary<string, int> ByStatus,
        IReadOnlyDictionary<string, int> ByCategory,
        IReadOnlyDictionary<string, int> ByOperator);

    /// <summary>Помесячная точка добычи (сводка по скважине или месторождению).</summary>
    public sealed record MonthlyMetricPoint(
        int Year,
        int Month,
        double Oil,
        double Gas,
        double Water,
        double WaterCut);

    /// <summary>Метрики добычи: накопленные объёмы, обводнённость и активный период.</summary>
    public sealed record ProductionMetrics(
        string Kind,
        string Entity,
        double CumOil,
        double CumGas,
        double CumWater,
        double WaterCut,
        string? FirstMonth,
        string? LastMonth,
        int ActiveMonths,
        IReadOnlyList<MonthlyMetricPoint> Monthly);

    /// <summary>Компактная сводка прогноза: ОИЗ (remaining reserves), темп падения, накопления.</summary>
    public sealed record ProductionForecastSummary(
        int? WellId,
        string Mode,
        string? CutoffDate,
        bool IsStopped,
        double? RemainingReserves,
        double? CumOilAtCutoff,
        double? EconomicCumOil,
        double? DeclineRateMonthly,
        double? DeclineRateAnnual,
        double? DeclineRateAnnualPct,
        double? Qi,
        double? B,
        double? AccuracyMape);

    /// <summary>Помесячная добыча SODIR по месторождению (oil/water в млн Sm³, газ в млрд Sm³).</summary>
    public sealed record SodirFieldMonthly(
        int Year,
        int Month,
        double OilMillSm3,
        double GasBillSm3,
        double WaterMillSm3,
        double OeMillSm3);
}
