namespace GeoPulse.WebAPI.Models.Api
{
    /// <summary>Точка помесячного ряда добычи (факт или прогноз): нефть и вода, м³.</summary>
    public record ForecastPointDto
    {
        public int Year { get; init; }

        public int Month { get; init; }

        public double Oil { get; init; }

        public double Water { get; init; }
    }

    /// <summary>Граница факта и прогноза — последний фактический месяц.</summary>
    public record ForecastBoundaryDto
    {
        public int Year { get; init; }

        public int Month { get; init; }
    }

    /// <summary>Метрики качества моделей на отложенной выборке (нефть + обводнённость).</summary>
    public record ForecastMetricsDto
    {
        public double? OilMae { get; init; }

        public double? OilMape { get; init; }

        public double? WaterCutMae { get; init; }

        public double? WaterCutMape { get; init; }
    }

    /// <summary>Точность модели на валидационном окне (ретропрогноз): MAE м³/сут и MAPE %.</summary>
    public record ModelAccuracyDto
    {
        public double? Mae { get; init; }

        public double? Mape { get; init; }
    }

    /// <summary>Параметры кривой падения Арпса (DiMonthly — мес⁻¹, DiAnnual — год⁻¹, DiAnnualPct — эффективное годовое, %).</summary>
    public record ArpsParametersDto
    {
        public double Qi { get; init; }

        public double DiMonthly { get; init; }

        public double DiAnnual { get; init; }

        public double DiAnnualPct { get; init; }

        public double B { get; init; }
    }

    /// <summary>Параметры характеристики вытеснения ln(ВНФ) = A + B·Qн.нак.</summary>
    public record WorParametersDto
    {
        public double InterceptA { get; init; }

        public double SlopeB { get; init; }

        public double EconomicWaterCut { get; init; }

        /// <summary>Коэффициент детерминации выбранного участка тренда.</summary>
        public double RSquared { get; init; }

        /// <summary>Накопленная нефть в начале выбранного участка тренда, м³.</summary>
        public double TrendStartCumOil { get; init; }

        /// <summary>Накопленная нефть в конце выбранного участка тренда, м³.</summary>
        public double TrendEndCumOil { get; init; }

        /// <summary>Длина выбранного участка тренда, месяцев.</summary>
        public int TrendMonths { get; init; }
    }

    /// <summary>Точка прогноза Арпс+ВНФ (дебиты м³/сут, накопления м³, обводнённость доли).</summary>
    public record ArpsWorPointDto
    {
        public int Year { get; init; }

        public int Month { get; init; }

        public double OilRate { get; init; }

        public double WaterRate { get; init; }

        public double WaterCut { get; init; }

        public double CumOil { get; init; }

        public double CumWater { get; init; }
    }

    /// <summary>
    /// Фактическая точка ВНФ (накопленная нефть м³ → текущий ВНФ q_в/q_н) для полулогарифмического
    /// графика. Год и месяц позволяют интерфейсу сопоставить точку с ползунком участка тренда.
    /// </summary>
    public record WorActualPointDto
    {
        public int Year { get; init; }

        public int Month { get; init; }

        public double CumOil { get; init; }

        public double Wor { get; init; }
    }

    /// <summary>Результат детерминированного расчёта Арпс + ВНФ.</summary>
    public record ArpsWorDto
    {
        public bool TrendAvailable { get; init; }

        public ArpsParametersDto? Arps { get; init; }

        public WorParametersDto? Wor { get; init; }

        public double? RemainingReserves { get; init; }

        /// <summary>Накопленная нефть на дату отсечки (сумма по активным скважинам), м³.</summary>
        public double CumOilAtCutoff { get; init; }

        /// <summary>Накопленная нефть в точке экономического предела, м³.</summary>
        public double? EconomicCumOil { get; init; }

        /// <summary>Предел достигнут по обводнённости 98% (иначе — по дебиту 5 м³/сут).</summary>
        public bool EconomicLimitByWaterCut { get; init; }

        /// <summary>Начало фактически использованного окна аппроксимации Арпса ("yyyy-MM").</summary>
        public string? ArpsWindowStart { get; init; }

        /// <summary>Конец фактически использованного окна аппроксимации Арпса ("yyyy-MM").</summary>
        public string? ArpsWindowEnd { get; init; }

        /// <summary>Длина окна аппроксимации Арпса, месяцев (включая границы).</summary>
        public int ArpsWindowMonths { get; init; }

        public ForecastBoundaryDto? EconomicLimit { get; init; }

        public IReadOnlyList<ArpsWorPointDto> Series { get; init; } = Array.Empty<ArpsWorPointDto>();

        public ModelAccuracyDto? Accuracy { get; init; }
    }

    /// <summary>Данные для графика характеристики вытеснения (ВНФ от накопленной нефти).</summary>
    public record WorChartDto
    {
        public IReadOnlyList<WorActualPointDto> Actual { get; init; } = Array.Empty<WorActualPointDto>();

        public double? InterceptA { get; init; }

        public double? SlopeB { get; init; }

        public double EconomicWaterCut { get; init; } = 0.98;

        /// <summary>Накопленная нефть в точке экономического предела, м³.</summary>
        public double? EconomicCumOil { get; init; }

        /// <summary>Начало выбранного участка тренда, м³.</summary>
        public double? TrendStartCumOil { get; init; }

        /// <summary>Конец выбранного участка тренда, м³.</summary>
        public double? TrendEndCumOil { get; init; }

        /// <summary>Начало выбранного участка тренда ("yyyy-MM") — по нему ползунок встаёт на авто-выбор.</summary>
        public string? TrendStartMonth { get; init; }

        /// <summary>Конец выбранного участка тренда ("yyyy-MM") — по нему ползунок встаёт на авто-выбор.</summary>
        public string? TrendEndMonth { get; init; }

        /// <summary>Коэффициент детерминации выбранного участка тренда.</summary>
        public double? RSquared { get; init; }

        /// <summary>Длина выбранного участка тренда, месяцев.</summary>
        public int TrendMonths { get; init; }
    }

    /// <summary>Ответ /api/forecast: факт, детерминированный и ML-прогноз, ВНФ, точность и метрики.</summary>
    public record ForecastResponseDto
    {
        /// <summary>Факт (м³/сут) до границы прогноза включительно.</summary>
        public IReadOnlyList<ForecastPointDto> Actual { get; init; } = Array.Empty<ForecastPointDto>();

        /// <summary>Факт после границы прогноза (ретро-валидация), м³/сут.</summary>
        public IReadOnlyList<ForecastPointDto> Validation { get; init; } = Array.Empty<ForecastPointDto>();

        /// <summary>Граница факта и прогноза — последний фактический месяц.</summary>
        public ForecastBoundaryDto? Boundary { get; init; }

        /// <summary>Дата отсечки истории ("yyyy-MM").</summary>
        public string? CutoffDate { get; init; }

        /// <summary>Режим расчёта: retro (валидация) или current (от конца истории).</summary>
        public string Mode { get; init; } = "retro";

        /// <summary>Фонд остановлен на момент прогноза — базовый прогноз строго 0.</summary>
        public bool IsStopped { get; init; }

        /// <summary>Минимальный рентабельный дебит для линии экономического предела, м³/сут.</summary>
        public double EconomicLimitRate { get; init; } = 5.0;

        /// <summary>ML-прогноз (CatBoost + ONNX), м³/сут.</summary>
        public IReadOnlyList<ForecastPointDto> Forecast { get; init; } = Array.Empty<ForecastPointDto>();

        /// <summary>Детерминированный прогноз Арпс + ВНФ (промышленный эталон).</summary>
        public ArpsWorDto ArpsWor { get; init; } = new();

        /// <summary>Данные графика характеристики вытеснения.</summary>
        public WorChartDto WorChart { get; init; } = new();

        /// <summary>Точность ML-модели на валидационном окне.</summary>
        public ModelAccuracyDto? MlAccuracy { get; init; }

        /// <summary>Точность Арпс+ВНФ на валидационном окне.</summary>
        public ModelAccuracyDto? ArpsAccuracy { get; init; }

        /// <summary>Метрики обучения ML-моделей (из Models/forecast_metrics.json).</summary>
        public ForecastMetricsDto? Metrics { get; init; }
    }
}
