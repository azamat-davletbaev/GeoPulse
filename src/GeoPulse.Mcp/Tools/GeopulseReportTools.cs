using System.ComponentModel;
using GeoPulse.Mcp.Ports;
using GeoPulse.Mcp.Telemetry;

namespace GeoPulse.Mcp.Tools
{
    /// <summary>
    /// Инструмент <c>generate_production_report</c>: валидирует параметры отчёта и возвращает
    /// готовую относительную ссылку API (<c>/api/Reports/...</c>) с кратким описанием листов.
    /// Сам файл по HTTP не скачивается — ссылка открывается пользователем в UI/браузере.
    /// </summary>
    public sealed class GeopulseReportTools
    {
        /// <summary>Создаёт ссылку на отчёт по месторождению или по скважине Volve.</summary>
        /// <param name="scope">Область отчёта: <c>field</c> или <c>well</c>.</param>
        /// <param name="npdWellBoreCode">Код ствола НПД; обязателен для <c>scope=well</c>.</param>
        /// <param name="format">Формат: <c>xlsx</c> (по умолчанию) или <c>csv</c> (только field).</param>
        /// <param name="cancellationToken">Токен отмены.</param>
        [Description("Generate a ready-to-download production report link and a short sheet summary. " +
                     "scope=field returns /api/Reports/monthly.xlsx (sheets: Сводка, Помесячно, По скважинам) " +
                     "or /api/Reports/monthly.csv (format=csv). scope=well with npdWellBoreCode returns " +
                     "/api/Reports/wells/{npdWellBoreCode}.xlsx (sheets: Скважина, Помесячно). " +
                     "Use list_volve_wells first if the well code is unknown.")]
        public Task<ProductionReportLink> GenerateProductionReportAsync(
            [Description("Report scope: field or well")] string scope,
            [Description("Volve NPD wellbore code; required when scope=well")] int? npdWellBoreCode = null,
            [Description("Report format: xlsx (default) or csv (csv is available only for scope=field)")] string? format = null,
            CancellationToken cancellationToken = default) =>
            McpToolTelemetry.InvokeAsync("generate_production_report", _ =>
            {
                var result = BuildReportLink(scope, npdWellBoreCode, format);
                return Task.FromResult(result);
            }, cancellationToken);

        private static ProductionReportLink BuildReportLink(string scope, int? npdWellBoreCode, string? format)
        {
            var normalizedScope = (scope ?? string.Empty).Trim().ToLowerInvariant();
            if (normalizedScope is not ("field" or "well"))
            {
                throw new ArgumentException("scope must be 'field' or 'well'.");
            }

            var normalizedFormat = string.IsNullOrWhiteSpace(format)
                ? "xlsx"
                : format.Trim().ToLowerInvariant();
            if (normalizedFormat is "excel")
            {
                normalizedFormat = "xlsx";
            }

            if (normalizedFormat is not ("xlsx" or "csv"))
            {
                throw new ArgumentException("format must be 'xlsx' or 'csv'.");
            }

            if (normalizedScope == "field")
            {
                if (normalizedFormat == "csv")
                {
                    return new ProductionReportLink(
                        "field",
                        null,
                        "csv",
                        "/api/Reports/monthly.csv",
                        "Скачать CSV (.csv)",
                        ["Помесячно (CSV)"],
                        "Помесячный отчёт по месторождению Volve в CSV: Year, Month, OilVol, WaterVol, WaterCutPct.");
                }

                return new ProductionReportLink(
                    "field",
                    null,
                    "xlsx",
                    "/api/Reports/monthly.xlsx",
                    "Скачать Excel (.xlsx)",
                    ["Сводка", "Помесячно", "По скважинам"],
                    "Excel-отчёт по месторождению Volve: лист «Сводка» (нефть/вода/период/число скважин), " +
                    "«Помесячно» (год, месяц, нефть, вода, обводнённость) и «По скважинам».");
            }

            if (npdWellBoreCode is null || npdWellBoreCode <= 0)
            {
                throw new ArgumentException("npdWellBoreCode is required and must be positive when scope='well'.");
            }

            if (normalizedFormat == "csv")
            {
                throw new ArgumentException("CSV report is available only for scope='field'; use format='xlsx' for a well report.");
            }

            var code = npdWellBoreCode.Value;
            return new ProductionReportLink(
                "well",
                code,
                "xlsx",
                $"/api/Reports/wells/{code}.xlsx",
                "Скачать Excel (.xlsx)",
                ["Скважина", "Помесячно"],
                $"Excel-отчёт по скважине Volve с кодом НПД {code}: лист «Скважина» (имя, месторождение, " +
                "суммарные нефть/вода, период, доля) и «Помесячно» (год, месяц, нефть, вода, обводнённость).");
        }
    }
}
