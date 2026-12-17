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
        /// <summary>Число регистрируемых инструментов (GeoPulse x3 + 1C чтение x2 + 1C черновики x2).</summary>
        public const int ToolCount = 7;

        /// <summary>Число read-only инструментов (первые пять; create-инструменты не read-only).</summary>
        private const int ReadOnlyToolCount = 5;

        /// <summary>Имена инструментов (совпадают с MCP tool name).</summary>
        public static readonly IReadOnlyList<string> ToolNames =
        [
            "get_wells_by_field",
            "get_production_metrics",
            "get_production_forecast",
            "get_1c_warehouse_stock",
            "get_1c_maintenance_orders",
            "create_1c_issue_request",
            "create_1c_purchase_request"
        ];

        /// <summary>Конструктор.</summary>
        public GeopulseToolSet(
            GeopulseWellTools wells,
            GeopulseProductionTools production,
            GeopulseForecastTools forecast,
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
                CreateFunction(oneC, nameof(OneCTools.Create1CIssueRequestAsync), ToolNames[5],
                    "Create an unposted warehouse issue draft (OrderType=issue) in 1C when stock is available."),
                CreateFunction(oneC, nameof(OneCTools.Create1CPurchaseRequestAsync), ToolNames[6],
                    "Create an unposted procurement request draft (OrderType=procurement) in 1C when stock is 0.")
            };

            // Первые пять инструментов — read-only (чтение), два create-инструмента — запись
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
