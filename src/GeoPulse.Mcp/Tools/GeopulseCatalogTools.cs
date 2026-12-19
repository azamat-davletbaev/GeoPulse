using System.ComponentModel;
using GeoPulse.Mcp.Ports;
using GeoPulse.Mcp.Telemetry;
using Microsoft.Extensions.DependencyInjection;

namespace GeoPulse.Mcp.Tools
{
    /// <summary>
    /// Каталоговые read-only инструменты SODIR: сводка по месторождениям
    /// (<c>get_sodir_fields_summary</c>) и по лицензиям (<c>get_sodir_licences_summary</c>).
    /// Данные — PostgreSQL через порт <see cref="ISodirCatalogReader"/>.
    /// </summary>
    public sealed class GeopulseCatalogTools
    {
        /// <summary>Максимальная длина выборки в ответе инструмента (top fields / licences).</summary>
        public const int MaxListItems = 15;

        private readonly IServiceScopeFactory _scopeFactory;

        /// <summary>Конструктор.</summary>
        public GeopulseCatalogTools(IServiceScopeFactory scopeFactory)
        {
            _scopeFactory = scopeFactory;
        }

        /// <summary>
        /// Возвращает агрегат по <c>sodir_fields</c>: общее число месторождений, разбивку по
        /// районам (North Sea / Norwegian Sea / Barents Sea), producing/shut-in и топ-15.
        /// </summary>
        [Description("Aggregate over the SODIR field catalog (sodir_fields): total field count, " +
                     "breakdown by main area/region (North Sea, Norwegian Sea, Barents Sea), " +
                     "producing vs shut-in counts and a list of top fields capped at 15 items.")]
        public Task<SodirFieldsSummary> GetSodirFieldsSummaryAsync(CancellationToken cancellationToken = default) =>
            McpToolTelemetry.InvokeAsync("get_sodir_fields_summary", async token =>
            {
                using var scope = _scopeFactory.CreateScope();
                var reader = scope.ServiceProvider.GetRequiredService<ISodirCatalogReader>();
                var summary = await reader.GetFieldsSummaryAsync(token).ConfigureAwait(false);

                // Ограничение дублируется в инструменте: адаптер может вернуть больше строк,
                // но LLM всегда получает компактную выборку.
                return summary.TopFields.Count <= MaxListItems
                    ? summary
                    : summary with { TopFields = summary.TopFields.Take(MaxListItems).ToList() };
            }, cancellationToken);

        /// <summary>
        /// Возвращает агрегат по <c>sodir_licences</c>: всего/активных, разбивку по районам,
        /// топ операторов и компактный список лицензий (до 15).
        /// </summary>
        [Description("Aggregate over the SODIR production licence catalog (sodir_licences): " +
                     "total and active licence counts, breakdown by main area, top operators " +
                     "and a compact list of licences capped at 15 items so the assistant can answer " +
                     "which licences exist and which are active.")]
        public Task<SodirLicencesSummary> GetSodirLicencesSummaryAsync(CancellationToken cancellationToken = default) =>
            McpToolTelemetry.InvokeAsync("get_sodir_licences_summary", async token =>
            {
                using var scope = _scopeFactory.CreateScope();
                var reader = scope.ServiceProvider.GetRequiredService<ISodirCatalogReader>();
                var summary = await reader.GetLicencesSummaryAsync(token).ConfigureAwait(false);

                return summary.Licences.Count <= MaxListItems
                    ? summary
                    : summary with { Licences = summary.Licences.Take(MaxListItems).ToList() };
            }, cancellationToken);
    }
}
