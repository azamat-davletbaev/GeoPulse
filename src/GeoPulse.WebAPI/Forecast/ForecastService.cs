using GeoPulse.Core.Models;
using GeoPulse.Core.Repositories;
using GeoPulse.WebAPI.Analytics;
using GeoPulse.WebAPI.Models.Api;
using Microsoft.Extensions.DependencyInjection;

namespace GeoPulse.WebAPI.Forecast
{
    /// <summary>
    /// Парный рекурсивный прогноз добычи (нефть + вода) на 6 месяцев вперёд.
    /// На каждом шаге модели предсказывают нефть и обводнённость, из которой
    /// восстанавливается объём воды: water = oil * wc / (1 - wc). Оба значения
    /// добавляются в историю, поэтому water_cut_lag_1 на следующем шаге считается
    /// динамически по прогнозным данным (а не по замороженной константе).
    /// </summary>
    public sealed class ForecastService
    {
        /// <summary>Горизонт прогноза, месяцев.</summary>
        public const int Horizon = 6;

        /// <summary>Минимум месяцев истории для построения признаков (нужен oil_lag_6).</summary>
        public const int MinHistoryMonths = 6;

        /// <summary>Месяц с меньшим числом суток считается неполным и масштабируется до полного.</summary>
        public const int MinDaysFullMonth = 25;

        private readonly IMonthlyProductionReader _analytics;
        private readonly IWellRepository _wells;
        private readonly IForecastModel _oilModel;
        private readonly IForecastModel _waterCutModel;
        private readonly ForecastMetrics _metrics;

        /// <summary>Конструктор (модели приходят как keyed-сервисы: "oil" и "watercut").</summary>
        public ForecastService(
            IMonthlyProductionReader analytics,
            IWellRepository wells,
            [FromKeyedServices("oil")] IForecastModel oilModel,
            [FromKeyedServices("watercut")] IForecastModel waterCutModel,
            ForecastMetrics metrics)
        {
            _analytics = analytics;
            _wells = wells;
            _oilModel = oilModel;
            _waterCutModel = waterCutModel;
            _metrics = metrics;
        }

        /// <summary>Обе модели загружены и готовы к инференсу.</summary>
        public bool IsAvailable => _oilModel.IsAvailable && _waterCutModel.IsAvailable;

        /// <summary>Прогноз по скважине (wellId задан) или по месторождению (wellId = null).</summary>
        public async Task<ForecastResponseDto> ForecastAsync(int? wellId, CancellationToken cancellationToken = default)
        {
            return wellId.HasValue
                ? await ForecastSingleWellAsync(wellId.Value, cancellationToken)
                : await ForecastFieldAsync(cancellationToken);
        }

        private async Task<ForecastResponseDto> ForecastSingleWellAsync(int wellId, CancellationToken cancellationToken)
        {
            var well = await _wells.GetByIdAsync(wellId, cancellationToken);
            if (well is null || !IsProducer(well))
            {
                return new ForecastResponseDto { Metrics = MapMetrics() };
            }

            var monthly = await _analytics.GetMonthlyByWellAsync(wellId, cancellationToken);
            var series = BuildSeries(monthly);
            var actual = series
                .Select(p => new ForecastPointDto { Year = p.Year, Month = p.Month, Oil = p.Oil, Water = p.Water })
                .ToList();
            var (forecast, boundary) = ForecastPoints(series);

            return new ForecastResponseDto
            {
                Actual = actual,
                Forecast = forecast,
                Boundary = boundary,
                Metrics = MapMetrics()
            };
        }

        private async Task<ForecastResponseDto> ForecastFieldAsync(CancellationToken cancellationToken)
        {
            var wells = await _wells.GetAllAsync(cancellationToken);
            var monthly = await _analytics.GetAllMonthlyAsync(cancellationToken);

            var producing = wells.Where(IsProducer).ToList();
            var byWell = monthly
                .GroupBy(m => m.WellId)
                .ToDictionary(g => g.Key, g => BuildSeries(g));

            var actual = AggregateActual(
                producing.Where(w => byWell.ContainsKey(w.Id)).SelectMany(w => byWell[w.Id]));

            var forecastPairs = new List<(List<ForecastPointDto> Forecast, (int Year, int Month) Boundary)>();
            foreach (var well in producing)
            {
                if (!byWell.TryGetValue(well.Id, out var series))
                {
                    continue;
                }

                var (forecast, boundary) = ForecastPoints(series);
                if (boundary is null)
                {
                    continue;
                }

                forecastPairs.Add((forecast, (boundary.Year, boundary.Month)));
            }

            if (forecastPairs.Count == 0)
            {
                return new ForecastResponseDto { Actual = actual, Metrics = MapMetrics() };
            }

            var fieldBoundary = forecastPairs
                .Select(p => p.Boundary)
                .OrderByDescending(b => b.Year)
                .ThenByDescending(b => b.Month)
                .First();

            // Суммируем по месяцам только скважины, ещё работавшие на границе месторождения
            // (скважины, остановленные раньше, дают 0 в будущее — физически корректно).
            var fieldForecast = new List<ForecastPointDto>(Horizon);
            for (var k = 0; k < Horizon; k++)
            {
                double oil = 0, water = 0;
                var year = 0;
                var month = 0;
                foreach (var (forecast, boundary) in forecastPairs)
                {
                    if (boundary != fieldBoundary)
                    {
                        continue;
                    }

                    var point = forecast[k];
                    year = point.Year;
                    month = point.Month;
                    oil += point.Oil;
                    water += point.Water;
                }

                fieldForecast.Add(new ForecastPointDto { Year = year, Month = month, Oil = oil, Water = water });
            }

            return new ForecastResponseDto
            {
                Actual = actual,
                Forecast = fieldForecast,
                Boundary = new ForecastBoundaryDto { Year = fieldBoundary.Year, Month = fieldBoundary.Month },
                Metrics = MapMetrics()
            };
        }

        /// <summary>Рекурсивный прогноз одной серии: возвращает 6 точек прогноза и границу факта.</summary>
        private (List<ForecastPointDto> Forecast, ForecastBoundaryDto? Boundary) ForecastPoints(List<MonthlyPoint> series)
        {
            if (series.Count < MinHistoryMonths)
            {
                return (new List<ForecastPointDto>(), null);
            }

            var normalized = NormalizeTrailingPartial(series);
            var oilHistory = normalized.Select(p => p.Oil).ToList();
            var waterHistory = normalized.Select(p => p.Water).ToList();
            var last = normalized[^1];

            var forecast = new List<ForecastPointDto>(Horizon);
            var (year, month) = (last.Year, last.Month);

            for (var step = 0; step < Horizon; step++)
            {
                (year, month) = NextMonth(year, month);

                var features = ForecastFeatures.Build(oilHistory, waterHistory, month);
                var oil = Math.Max(0.0, _oilModel.Predict(features));
                var waterCut = Math.Clamp(
                    _waterCutModel.Predict(features), 0.0, ForecastFeatures.WaterCutClipMax);
                var water = oil * waterCut / (1.0 - waterCut);

                forecast.Add(new ForecastPointDto { Year = year, Month = month, Oil = oil, Water = water });

                // Обновляем историю и нефтью, и водой — для динамического water_cut_lag_1.
                oilHistory.Add(oil);
                waterHistory.Add(water);
            }

            return (forecast, new ForecastBoundaryDto { Year = last.Year, Month = last.Month });
        }

        /// <summary>
        /// Если крайний месяц неполный (&lt; 25 суток), его дебит масштабируется до полного месяца,
        /// чтобы не занижать старт рекурсивного прогноза (обводнённость при этом не меняется).
        /// </summary>
        private static List<MonthlyPoint> NormalizeTrailingPartial(List<MonthlyPoint> series)
        {
            var result = new List<MonthlyPoint>(series);
            var last = result[^1];
            if (last.Days <= 0 || last.Days >= MinDaysFullMonth)
            {
                return result;
            }

            var daysInMonth = DateTime.DaysInMonth(last.Year, last.Month);
            var scale = (double)daysInMonth / last.Days;
            result[^1] = new MonthlyPoint(last.Year, last.Month, last.Oil * scale, last.Water * scale, last.Days);
            return result;
        }

        private static List<MonthlyPoint> BuildSeries(IEnumerable<MonthlyProduction> monthly) =>
            monthly
                .OrderBy(m => m.Year)
                .ThenBy(m => m.Month)
                .Select(m => new MonthlyPoint(m.Year, m.Month, m.OilVolSum, m.WaterVolSum, m.DaysCount))
                .ToList();

        private static List<ForecastPointDto> AggregateActual(IEnumerable<MonthlyPoint> points) =>
            points
                .GroupBy(p => (p.Year, p.Month))
                .OrderBy(g => g.Key.Year)
                .ThenBy(g => g.Key.Month)
                .Select(g => new ForecastPointDto
                {
                    Year = g.Key.Year,
                    Month = g.Key.Month,
                    Oil = g.Sum(p => p.Oil),
                    Water = g.Sum(p => p.Water)
                })
                .ToList();

        private static bool IsProducer(Well well) =>
            string.Equals(well.Type, "OP", StringComparison.OrdinalIgnoreCase);

        private static (int Year, int Month) NextMonth(int year, int month) =>
            month == 12 ? (year + 1, 1) : (year, month + 1);

        private ForecastMetricsDto MapMetrics() => new()
        {
            OilMae = _metrics.OilMae,
            OilMape = _metrics.OilMape,
            WaterCutMae = _metrics.WaterCutMae,
            WaterCutMape = _metrics.WaterCutMape
        };

        private readonly record struct MonthlyPoint(int Year, int Month, double Oil, double Water, int Days);
    }
}

