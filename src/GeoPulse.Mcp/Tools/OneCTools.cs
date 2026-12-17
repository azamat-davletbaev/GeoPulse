using System.ComponentModel;
using GeoPulse.Mcp.OneC;
using GeoPulse.Mcp.Telemetry;

namespace GeoPulse.Mcp.Tools
{
    /// <summary>
    /// Инструменты 1C:Enterprise: остатки склада (<c>get_1c_warehouse_stock</c>), заявки на
    /// ремонт/закупку (<c>get_1c_maintenance_orders</c>) и создание непроведённых черновиков
    /// заявок (<c>create_1c_issue_request</c>, <c>create_1c_purchase_request</c>), через
    /// <see cref="IOneCClient"/>.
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

        /// <summary>
        /// Непроведённый черновик заявки на выдачу со склада (<c>OrderType="issue"</c>),
        /// когда требуемая позиция есть в наличии.
        /// </summary>
        [Description("Create an UNPOSTED warehouse issue draft (OrderType=issue) in 1C when the item is in stock.")]
        public Task<MaintenanceOrder> Create1CIssueRequestAsync(
            [Description("Well or field reference (e.g. VOLVE / 15/9-F-5)")] string wellOrField,
            [Description("Equipment name or code to issue (e.g. УЗ-001 Wellhead Valve)")] string equipment,
            [Description("Quantity to issue")] double quantity = 1,
            [Description("Priority, e.g. High, Средний, Низкий")] string priority = "High",
            CancellationToken cancellationToken = default) =>
            McpToolTelemetry.InvokeAsync("create_1c_issue_request", token =>
                _client.CreateMaintenanceOrderAsync("issue", wellOrField, equipment, quantity, priority, token),
                cancellationToken);

        /// <summary>
        /// Непроведённый черновик заявки на закупку (<c>OrderType="procurement"</c>),
        /// когда остаток на складе равен нулю.
        /// </summary>
        [Description("Create an UNPOSTED equipment procurement request draft (OrderType=procurement) in 1C when stock is 0.")]
        public Task<MaintenanceOrder> Create1CPurchaseRequestAsync(
            [Description("Well or field reference (e.g. VOLVE / 15/9-F-5)")] string wellOrField,
            [Description("Equipment name or code to procure (e.g. ППД-001 Water Injection Pump)")] string equipment,
            [Description("Quantity to procure")] double quantity = 1,
            [Description("Priority, e.g. High, Средний, Низкий")] string priority = "High",
            CancellationToken cancellationToken = default) =>
            McpToolTelemetry.InvokeAsync("create_1c_purchase_request", token =>
                _client.CreateMaintenanceOrderAsync("procurement", wellOrField, equipment, quantity, priority, token),
                cancellationToken);
    }
}
