using GeoPulse.Mcp.Ports;
using GeoPulse.WebAPI.Forecast;

namespace GeoPulse.WebAPI.Mcp
{
    /// <summary>
    /// Адаптер порта прогноза: резолвит scoped <see cref="ForecastService"/> в собственном
    /// scope (адаптер singleton) и сжимает тяжёлый <c>ForecastResponseDto</c> до компактной
    /// сводки ОИЗ/темпа падения для MCP-инструмента.
    /// </summary>
    public sealed class ProductionForecastService : IProductionForecastService
    {
        private readonly IServiceScopeFactory _scopeFactory;

        /// <summary>Конструктор.</summary>
        public ProductionForecastService(IServiceScopeFactory scopeFactory)
        {
            _scopeFactory = scopeFactory;
        }

        /// <inheritdoc />
        public async Task<ProductionForecastSummary?> GetForecastAsync(
            int? wellId,
            string mode,
            string? cutoffDate,
            CancellationToken cancellationToken = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var forecast = scope.ServiceProvider.GetRequiredService<ForecastService>();
            if (!forecast.IsAvailable)
            {
                return null;
            }

            var result = await forecast.ForecastAsync(
                wellId,
                mode,
                cutoffDate,
                cancellationToken: cancellationToken);

            var arps = result.ArpsWor;
            return new ProductionForecastSummary(
                wellId,
                result.Mode,
                result.CutoffDate,
                result.IsStopped,
                arps.RemainingReserves,
                arps.CumOilAtCutoff,
                arps.EconomicCumOil,
                arps.Arps?.DiMonthly,
                arps.Arps?.DiAnnual,
                arps.Arps?.DiAnnualPct,
                arps.Arps?.Qi,
                arps.Arps?.B,
                result.MlAccuracy?.Mape);
        }
    }
}
