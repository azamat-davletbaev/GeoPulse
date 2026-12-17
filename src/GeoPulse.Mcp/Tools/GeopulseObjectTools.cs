using System.ComponentModel;
using GeoPulse.Mcp.Ports;
using GeoPulse.Mcp.Telemetry;
using Microsoft.Extensions.DependencyInjection;

namespace GeoPulse.Mcp.Tools
{
    /// <summary>
    /// Инструменты подробных карточек объектов карты: ствол SODIR (<c>get_wellbore_info</c>) и
    /// лицензия SODIR (<c>get_licence_info</c>). Read-only, данные — PostgreSQL через порты
    /// <see cref="ISodirWellboreReader"/> и <see cref="ISodirLicenceReader"/>; scoped-зависимости
    /// резолвятся внутри вызова через <see cref="IServiceScopeFactory"/>.
    /// </summary>
    public sealed class GeopulseObjectTools
    {
        private readonly IServiceScopeFactory _scopeFactory;

        /// <summary>Конструктор.</summary>
        public GeopulseObjectTools(IServiceScopeFactory scopeFactory)
        {
            _scopeFactory = scopeFactory;
        }

        /// <summary>
        /// Возвращает подробную карточку ствола SODIR: месторождение, лицензия, оператор, статус,
        /// глубины (MD/TVD), буровая установка, даты и до 15 горизонтов.
        /// </summary>
        [Description("Detailed SODIR wellbore card by wellbore name (e.g. 25/11-8, 17/4-1, 15/9-F-12) " +
                     "or NPD wellbore code: field, discovery, production licence, operator, status, purpose, " +
                     "content, well type, water depth, total depth (MD), final vertical depth (TVD), " +
                     "drilling facility, entry/completion dates and formation tops.")]
        public Task<WellboreInfo> GetWellboreInfoAsync(
            [Description("Wellbore name (e.g. 25/11-8, 17/4-1, 15/9-F-12) or numeric NPD wellbore code")] string wellboreQuery,
            CancellationToken cancellationToken = default) =>
            McpToolTelemetry.InvokeAsync("get_wellbore_info", async token =>
            {
                var query = (wellboreQuery ?? string.Empty).Trim();
                if (query.Length == 0)
                {
                    throw new ArgumentException("Укажите имя ствола или код НПД (например, 25/11-8).");
                }

                using var scope = _scopeFactory.CreateScope();
                var reader = scope.ServiceProvider.GetRequiredService<ISodirWellboreReader>();
                var info = await reader.GetWellboreInfoAsync(query, token).ConfigureAwait(false);
                return info ?? throw new ArgumentException(
                    $"Ствол «{query}» не найден в справочнике SODIR (sodir_wellbores).");
            }, cancellationToken);

        /// <summary>
        /// Возвращает подробную карточку лицензии SODIR: статус, даты, площади, фаза, оператор
        /// и связанные месторождения/открытия/стволы (по <c>ProductionLicence</c>).
        /// </summary>
        [Description("Detailed SODIR production licence card by licence name (e.g. 1174 S, PL 1174 S, " +
                     "1283, PL 1283) or NPD licence id: status, activity, area, issue/valid dates, phase, " +
                     "operator, linked fields, discoveries, wellbore count and sample wellbores.")]
        public Task<LicenceInfo> GetLicenceInfoAsync(
            [Description("Licence name (e.g. 1174 S, PL 1174 S, 1283, PL 1283) or numeric NPD licence id")] string licenceQuery,
            CancellationToken cancellationToken = default) =>
            McpToolTelemetry.InvokeAsync("get_licence_info", async token =>
            {
                var query = (licenceQuery ?? string.Empty).Trim();
                if (query.Length == 0)
                {
                    throw new ArgumentException("Укажите имя лицензии или код НПД (например, 1174 S или 1283).");
                }

                using var scope = _scopeFactory.CreateScope();
                var reader = scope.ServiceProvider.GetRequiredService<ISodirLicenceReader>();
                var info = await reader.GetLicenceInfoAsync(query, token).ConfigureAwait(false);
                return info ?? throw new ArgumentException(
                    $"Лицензия «{query}» не найдена в справочнике SODIR (sodir_licences).");
            }, cancellationToken);
    }
}
