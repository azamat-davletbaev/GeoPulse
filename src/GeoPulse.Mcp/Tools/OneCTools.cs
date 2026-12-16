using System.ComponentModel;
using GeoPulse.Mcp.OneC;
using GeoPulse.Mcp.Telemetry;

namespace GeoPulse.Mcp.Tools
{
    /// <summary>
    /// Инструменты 1C:Enterprise: остатки склада (<c>get_1c_warehouse_stock</c>) и заявки на
    /// ремонт/закупку (<c>get_1c_maintenance_orders</c>). Read-only, через <see cref="IOneCClient"/>.
    /// </summary>
    public sealed class OneCTools
    {
        private readonly IOneCClient _client;

        /// <summary>Конструктор.</summary>
        public OneCTools(IOneCClient client)
        {
            _client = client;
        }

        /// <summary>Остатки склада: ЭЦН, НКТ, задвижки.</summary>
        [Description("Warehouse stock availability from 1C: submersible pumps (ESP), tubing, valves.")]
        public Task<IReadOnlyList<WarehouseStockItem>> Get1CWarehouseStockAsync(
            [Description("Item category filter, e.g. ESP, tubing or valves")] string? itemCategory = null,
            [Description("Well or field reference (e.g. VOLVE)")] string? field = null,
            CancellationToken cancellationToken = default) =>
            McpToolTelemetry.InvokeAsync("get_1c_warehouse_stock", token =>
                _client.GetWarehouseStockAsync(itemCategory, field, token), cancellationToken);

        /// <summary>Заявки на ремонт скважин / закупку оборудования.</summary>
        [Description("Well workover and equipment procurement requests from 1C.")]
        public Task<IReadOnlyList<MaintenanceOrder>> Get1CMaintenanceOrdersAsync(
            [Description("Well or field reference (e.g. VOLVE)")] string? field = null,
            [Description("Status filter, e.g. Открыт or ВРаботе")] string? status = null,
            CancellationToken cancellationToken = default) =>
            McpToolTelemetry.InvokeAsync("get_1c_maintenance_orders", token =>
                _client.GetMaintenanceOrdersAsync(field, status, token), cancellationToken);
    }
}
