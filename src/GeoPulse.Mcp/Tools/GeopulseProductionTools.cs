using System.ComponentModel;
using GeoPulse.Core.Repositories;
using GeoPulse.Mcp.Ports;
using GeoPulse.Mcp.Telemetry;
using Microsoft.Extensions.DependencyInjection;

namespace GeoPulse.Mcp.Tools
{
    /// <summary>
    /// Инструмент <c>get_production_metrics</c>: накопленные/помесячные нефть, газ, вода,
    /// обводнённость и активный период для скважины Volve (по коду НПД) или месторождения SODIR.
    /// </summary>
    public sealed class GeopulseProductionTools
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IProductionMetricsService _metrics;

        /// <summary>Конструктор.</summary>
        public GeopulseProductionTools(
            IServiceScopeFactory scopeFactory,
            IProductionMetricsService metrics)
        {
            _scopeFactory = scopeFactory;
            _metrics = metrics;
        }

        /// <summary>Возвращает метрики добычи по скважине Volve или месторождению SODIR.</summary>
        [Description("Cumulative and monthly oil, gas, water, water-cut and active period. " +
                     "Pass wellCode for a Volve well or field for a SODIR field.")]
        public Task<ProductionMetrics> GetProductionMetricsAsync(
            [Description("Volve NPD wellbore code (e.g. 5351)")] int? wellCode = null,
            [Description("SODIR field name (e.g. ALBUSKJELL, TROLL)")] string? field = null,
            CancellationToken cancellationToken = default) =>
            McpToolTelemetry.InvokeAsync("get_production_metrics", async token =>
            {
                if (wellCode is null && string.IsNullOrWhiteSpace(field))
                {
                    throw new ArgumentException("Укажите wellCode (Volve) или field (SODIR).");
                }

                if (wellCode is { } code)
                {
                    using var scope = _scopeFactory.CreateScope();
                    var wells = scope.ServiceProvider.GetRequiredService<IWellRepository>();
                    var well = await wells.GetByNpdWellBoreCodeAsync(code, token).ConfigureAwait(false)
                        ?? throw new ArgumentException($"Скважина Volve с кодом НПД {code} не найдена.");

                    var wellMetrics = await _metrics
                        .GetVolveWellMetricsAsync(well.Id, well.Name, token)
                        .ConfigureAwait(false);

                    return wellMetrics
                        ?? throw new InvalidOperationException($"Нет данных добычи по скважине {code}.");
                }

                var fieldName = field!.Trim();
                var fieldMetrics = await _metrics
                    .GetSodirFieldMetricsAsync(fieldName, token)
                    .ConfigureAwait(false);

                return fieldMetrics
                    ?? throw new ArgumentException($"Нет данных добычи SODIR по месторождению «{fieldName}».");
            }, cancellationToken);
    }
}
