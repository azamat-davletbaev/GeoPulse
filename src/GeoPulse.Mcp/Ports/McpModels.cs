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

    /// <summary>Литостратиграфический горизонт (кровля/подошва, м), вскрытый стволом.</summary>
    public sealed record WellboreFormationTop(
        string Name,
        string? Level,
        string? ParentName,
        double TopDepth,
        double BottomDepth);

    /// <summary>
    /// Подробная карточка ствола SODIR (<c>sodir_wellbores</c>) с горизонтами
    /// (<c>sodir_wellbore_formation_tops</c>, до 15 по возрастанию <c>TopDepth</c>).
    /// </summary>
    public sealed record WellboreInfo(
        int NpdWellBoreCode,
        string WellboreName,
        string WellName,
        string? Field,
        string? Discovery,
        string? ProductionLicence,
        string Operator,
        string? Status,
        string? Purpose,
        string? Content,
        string? WellType,
        string Category,
        double? WaterDepth,
        double? TotalDepthMd,
        double? FinalVerticalDepthTvd,
        string? DrillingFacility,
        DateOnly? EntryDate,
        DateOnly? CompletionDate,
        IReadOnlyList<WellboreFormationTop> FormationTops);

    /// <summary>
    /// Подробная карточка лицензии SODIR (<c>sodir_licences</c>) со связанными стволами
    /// (<c>sodir_wellbores</c> по <c>ProductionLicence</c>): оператор, месторождения, открытия.
    /// </summary>
    public sealed record LicenceInfo(
        int NpdidLicence,
        string Name,
        string? LicensingActivityName,
        string? MainArea,
        string? Status,
        string? Stratigraphical,
        DateOnly? DateGranted,
        DateOnly? DateValidTo,
        double? OriginalArea,
        double? CurrentArea,
        string? PhaseCurrent,
        string? PartitionFrom,
        string? Operator,
        int WellboreCount,
        IReadOnlyList<string> Fields,
        IReadOnlyList<string> Discoveries,
        IReadOnlyList<string> SampleWellbores);
}
