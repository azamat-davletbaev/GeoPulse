using System.ComponentModel;
using GeoPulse.Mcp.Ports;
using GeoPulse.Mcp.Telemetry;

namespace GeoPulse.Mcp.Tools
{
    /// <summary>
    /// Инструмент <c>get_production_forecast</c>: остаточные извлекаемые запасы (ОИЗ) и темп
    /// падения из существующего <c>ForecastService</c> (через порт <see cref="IProductionForecastService"/>).
    /// </summary>
    public sealed class GeopulseForecastTools
    {
        private static readonly string[] ValidModes = ["current", "retro"];

        private readonly IProductionForecastService _forecast;

        /// <summary>Конструктор.</summary>
        public GeopulseForecastTools(IProductionForecastService forecast)
        {
            _forecast = forecast;
        }

        /// <summary>Возвращает компактную сводку прогноза (ОИЗ, темп падения, накопления).</summary>
        [Description("Remaining recoverable reserves (OIZ), decline rate and economic limit summary. " +
                     "Omit wellId for the field-level forecast.")]
        public Task<ProductionForecastSummary> GetProductionForecastAsync(
            [Description("Volve internal well id; null for field-level forecast")] int? wellId = null,
            [Description("Forecast mode: current (from end of history) or retro (backtest, default)")] string? mode = null,
            CancellationToken cancellationToken = default) =>
            McpToolTelemetry.InvokeAsync("get_production_forecast", async token =>
            {
                var resolvedMode = NormalizeMode(mode);
                var summary = await _forecast
                    .GetForecastAsync(wellId, resolvedMode, cutoffDate: null, token)
                    .ConfigureAwait(false);

                return summary ?? throw new InvalidOperationException(
                    "Прогноз недоступен: ML-модель не загружена или фонд отсутствует.");
            }, cancellationToken);

        private static string NormalizeMode(string? mode)
        {
            if (string.IsNullOrWhiteSpace(mode))
            {
                return "retro";
            }

            var normalized = mode.Trim().ToLowerInvariant();
            return ValidModes.Contains(normalized) ? normalized : "retro";
        }
    }
}
