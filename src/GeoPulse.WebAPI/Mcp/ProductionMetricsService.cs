using GeoPulse.Mcp.Ports;
using GeoPulse.WebAPI.Analytics;

namespace GeoPulse.WebAPI.Mcp
{
    /// <summary>
    /// Адаптер порта метрик добычи: Volve — через существующий <see cref="IMonthlyProductionReader"/>
    /// (ClickHouse gp.production_daily), SODIR — через <see cref="ISodirProductionReader"/>
    /// (gp.field_production_monthly). Read-only, без обращения к собственному HTTP API.
    /// </summary>
    public sealed class ProductionMetricsService : IProductionMetricsService
    {
        private readonly IMonthlyProductionReader _reader;
        private readonly ISodirProductionReader _sodirReader;

        /// <summary>Конструктор.</summary>
        public ProductionMetricsService(
            IMonthlyProductionReader reader,
            ISodirProductionReader sodirReader)
        {
            _reader = reader;
            _sodirReader = sodirReader;
        }

        /// <inheritdoc />
        public async Task<ProductionMetrics?> GetVolveWellMetricsAsync(
            int wellId,
            string wellName,
            CancellationToken cancellationToken = default)
        {
            var monthly = await _reader.GetMonthlyByWellAsync(wellId, cancellationToken);
            if (monthly.Count == 0)
            {
                return null;
            }

            var points = monthly
                .Select(m => new MonthlyMetricPoint(
                    m.Year,
                    m.Month,
                    Round(m.OilVolSum, 3),
                    Round(m.GasVolSum, 3),
                    Round(m.WaterVolSum, 3),
                    WaterCut(m.OilVolSum, m.WaterVolSum)))
                .ToList();

            var cumOil = monthly.Sum(m => m.OilVolSum);
            var cumGas = monthly.Sum(m => m.GasVolSum);
            var cumWater = monthly.Sum(m => m.WaterVolSum);
            var active = monthly.Where(m => m.OilVolSum > 0 || m.OnStreamHrsSum > 0).ToList();
            var (first, last) = ActivePeriod(active, monthly);

            return new ProductionMetrics(
                "volve-well",
                wellName,
                Round(cumOil, 3),
                Round(cumGas, 3),
                Round(cumWater, 3),
                WaterCut(cumOil, cumWater),
                MonthKey(first.Year, first.Month),
                MonthKey(last.Year, last.Month),
                active.Count,
                points);
        }

        /// <inheritdoc />
        public async Task<ProductionMetrics?> GetSodirFieldMetricsAsync(
            string field,
            CancellationToken cancellationToken = default)
        {
            var monthly = await _sodirReader.GetMonthlyAsync(field, cancellationToken);
            if (monthly.Count == 0)
            {
                return null;
            }

            var points = monthly
                .Select(m => new MonthlyMetricPoint(
                    m.Year,
                    m.Month,
                    Round(m.OilMillSm3, 6),
                    Round(m.GasBillSm3, 6),
                    Round(m.WaterMillSm3, 6),
                    WaterCut(m.OilMillSm3, m.WaterMillSm3)))
                .ToList();

            var cumOil = monthly.Sum(m => m.OilMillSm3);
            var cumGas = monthly.Sum(m => m.GasBillSm3);
            var cumWater = monthly.Sum(m => m.WaterMillSm3);
            var active = monthly.Where(m => m.OilMillSm3 > 0 || m.WaterMillSm3 > 0).ToList();
            var (first, last) = ActivePeriod(active, monthly);

            return new ProductionMetrics(
                "sodir-field",
                field,
                Round(cumOil, 6),
                Round(cumGas, 6),
                Round(cumWater, 6),
                WaterCut(cumOil, cumWater),
                MonthKey(first.Year, first.Month),
                MonthKey(last.Year, last.Month),
                active.Count,
                points);
        }

        private static (T First, T Last) ActivePeriod<T>(IReadOnlyList<T> active, IReadOnlyList<T> all)
            where T : notnull
        {
            var source = active.Count > 0 ? active : all;
            return (source[0], source[^1]);
        }

        private static double WaterCut(double oil, double water)
        {
            var total = oil + water;
            return total > 0 ? Math.Round(water / total, 4) : 0;
        }

        private static double Round(double value, int digits) => Math.Round(value, digits);

        private static string MonthKey(int year, int month) => $"{year:D4}-{month:D2}";
    }
}
