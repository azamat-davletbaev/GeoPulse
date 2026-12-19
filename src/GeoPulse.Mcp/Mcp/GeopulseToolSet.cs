using System.Reflection;
using GeoPulse.Mcp.Tools;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Server;

namespace GeoPulse.Mcp.Mcp
{
    /// <summary>
    /// Набор инструментов GeoPulse: строит <see cref="AIFunction"/> через
    /// <see cref="AIFunctionFactory"/> (для function-invocation в IChatClient) и MCP-инструменты
    /// <see cref="McpServerTool"/> через <see cref="McpServerTool.Create(AIFunction, McpServerToolCreateOptions)"/>
    /// (для HTTP/SSE endpoint /mcp). Одни и те же методы — единый источник логики.
    /// </summary>
    public sealed class GeopulseToolSet
    {
        /// <summary>
        /// Число регистрируемых инструментов (GeoPulse чтение x10: месторождение, добыча, прогноз,
        /// ствол, лицензия, каталог месторождений/лицензий, список скважин, траектория, отчёт
        /// + 1C чтение x2 + 1C черновики x2).
        /// </summary>
        public const int ToolCount = 14;

        /// <summary>Число read-only инструментов (первые двенадцать; create-инструменты не read-only).</summary>
        private const int ReadOnlyToolCount = 12;

        /// <summary>Имена инструментов (совпадают с MCP tool name).</summary>
        public static readonly IReadOnlyList<string> ToolNames =
        [
            "get_wells_by_field",
            "get_production_metrics",
            "get_production_forecast",
            "get_1c_warehouse_stock",
            "get_1c_maintenance_orders",
            "get_wellbore_info",
            "get_licence_info",
            "get_sodir_fields_summary",
            "get_sodir_licences_summary",
            "list_volve_wells",
            "get_well_trajectory_summary",
            "generate_production_report",
            "create_1c_issue_request",
            "create_1c_purchase_request"
        ];

        /// <summary>Конструктор.</summary>
        public GeopulseToolSet(
            GeopulseWellTools wells,
            GeopulseProductionTools production,
            GeopulseForecastTools forecast,
            GeopulseObjectTools objects,
            GeopulseCatalogTools catalog,
            GeopulseReportTools reports,
            OneCTools oneC)
        {
            Functions = new[]
            {
                CreateFunction(wells, nameof(GeopulseWellTools.GetWellsByFieldAsync), ToolNames[0],
                    "Count wells for a field and break them down by status, category and operator."),
                CreateFunction(production, nameof(GeopulseProductionTools.GetProductionMetricsAsync), ToolNames[1],
                    "Cumulative/monthly oil, gas, water, water-cut and active period for a Volve well or SODIR field."),
                CreateFunction(forecast, nameof(GeopulseForecastTools.GetProductionForecastAsync), ToolNames[2],
                    "Remaining recoverable reserves (OIZ) and decline rate from the forecast service."),
                CreateFunction(oneC, nameof(OneCTools.Get1CWarehouseStockAsync), ToolNames[3],
                    "Warehouse stock (submersible pumps/ESP, tubing, valves) from 1C:Enterprise."),
                CreateFunction(oneC, nameof(OneCTools.Get1CMaintenanceOrdersAsync), ToolNames[4],
                    "Well workover and equipment procurement requests from 1C:Enterprise."),
                CreateFunction(objects, nameof(GeopulseObjectTools.GetWellboreInfoAsync), ToolNames[5],
                    "Detailed SODIR wellbore card: field, licence, operator, status, depths and formation tops."),
                CreateFunction(objects, nameof(GeopulseObjectTools.GetLicenceInfoAsync), ToolNames[6],
                    "Detailed SODIR production licence card: status, dates, operator and linked fields/wellbores."),
                CreateFunction(catalog, nameof(GeopulseCatalogTools.GetSodirFieldsSummaryAsync), ToolNames[7],
                    "SODIR field catalog summary: total, main-area breakdown, producing/shut-in and top fields."),
                CreateFunction(catalog, nameof(GeopulseCatalogTools.GetSodirLicencesSummaryAsync), ToolNames[8],
                    "SODIR licence catalog summary: total/active, main-area breakdown, top operators and licence list."),
                CreateFunction(wells, nameof(GeopulseWellTools.ListVolveWellsAsync), ToolNames[9],
                    "List all Volve wells with wellId, NPD wellbore code, name, type OP/WI and status."),
                CreateFunction(wells, nameof(GeopulseWellTools.GetWellTrajectorySummaryAsync), ToolNames[10],
                    "Volve well trajectory summary: max MD/TVD/inclination and surface/bottom-hole coordinates."),
                CreateFunction(reports, nameof(GeopulseReportTools.GenerateProductionReportAsync), ToolNames[11],
                    "Build a ready-to-download production report URL (field/well, xlsx/csv) with sheet summary."),
                CreateFunction(oneC, nameof(OneCTools.Create1CIssueRequestAsync), ToolNames[12],
                    "Create an unposted warehouse issue draft (OrderType=issue) in 1C when stock is available."),
                CreateFunction(oneC, nameof(OneCTools.Create1CPurchaseRequestAsync), ToolNames[13],
                    "Create an unposted procurement request draft (OrderType=procurement) in 1C when stock is 0.")
            };

            // Первые двенадцать инструментов — read-only (чтение), два create-инструмента — запись
            // (создают непроведённые черновики заявок в 1C), поэтому ReadOnly = false.
            Tools = Functions
                .Select((function, index) => McpServerTool.Create(
                    function,
                    new McpServerToolCreateOptions { ReadOnly = index < ReadOnlyToolCount }))
                .ToList();
        }

        /// <summary>AIFunction-инструменты для function-invocation в IChatClient.</summary>
        public IReadOnlyList<AIFunction> Functions { get; }

        /// <summary>MCP-инструменты для HTTP/SSE сервера /mcp.</summary>
        public IReadOnlyList<McpServerTool> Tools { get; }

        private static AIFunction CreateFunction(object target, string methodName, string name, string description)
        {
            var method = target.GetType().GetMethod(methodName, BindingFlags.Public | BindingFlags.Instance)
                ?? throw new InvalidOperationException(
                    $"Не найден метод инструмента {target.GetType().Name}.{methodName}.");

            return AIFunctionFactory.Create(method, target, name, description, serializerOptions: null);
        }
    }
}
