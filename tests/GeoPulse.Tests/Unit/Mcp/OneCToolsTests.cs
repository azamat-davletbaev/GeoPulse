namespace GeoPulse.Tests.Unit.Mcp;

/// <summary>
/// Юнит-тесты create-инструментов 1C: create_1c_issue_request (OrderType=issue) и
/// create_1c_purchase_request (OrderType=procurement) пробрасывают заявку в IOneCClient.
/// </summary>
public sealed class OneCToolsTests
{
    private sealed class RecordingOneCClient : IOneCClient
    {
        public List<(string OrderType, string WellOrField, string Equipment, double Quantity, string Priority)>
            Created
        { get; } = new();

        public Task<IReadOnlyList<WarehouseStockItem>> GetWarehouseStockAsync(
            string? itemCategory,
            string? field,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<WarehouseStockItem>>(Array.Empty<WarehouseStockItem>());

        public Task<IReadOnlyList<MaintenanceOrder>> GetMaintenanceOrdersAsync(
            string? field,
            string? status,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<MaintenanceOrder>>(Array.Empty<MaintenanceOrder>());

        public Task<MaintenanceOrder> CreateMaintenanceOrderAsync(
            string orderType,
            string wellOrField,
            string equipment,
            double quantity,
            string priority,
            CancellationToken cancellationToken = default)
        {
            Created.Add((orderType, wellOrField, equipment, quantity, priority));
            return Task.FromResult(new MaintenanceOrder(
                "ВЗ-000001",
                "2026-12-17",
                orderType,
                "Черновик",
                wellOrField,
                equipment,
                quantity,
                priority));
        }
    }

    [Fact]
    public async Task Create1CIssueRequest_UsesIssueOrderTypeAndDraftStatus()
    {
        var client = new RecordingOneCClient();
        var tools = new OneCTools(client);

        var created = await tools.Create1CIssueRequestAsync("VOLVE / 15/9-F-5", "УЗ-001 Wellhead Valve", 2, "High");

        var call = Assert.Single(client.Created);
        Assert.Equal("issue", call.OrderType);
        Assert.Equal("VOLVE / 15/9-F-5", call.WellOrField);
        Assert.Equal("УЗ-001 Wellhead Valve", call.Equipment);
        Assert.Equal(2, call.Quantity);
        Assert.Equal("High", call.Priority);
        Assert.Equal("issue", created.OrderType);
        Assert.Equal("Черновик", created.Status);
    }

    [Fact]
    public async Task Create1CPurchaseRequest_UsesProcurementOrderTypeAndDefaults()
    {
        var client = new RecordingOneCClient();
        var tools = new OneCTools(client);

        var created = await tools.Create1CPurchaseRequestAsync("VOLVE / 15/9-F-5", "ППД-001 Water Injection Pump");

        var call = Assert.Single(client.Created);
        Assert.Equal("procurement", call.OrderType);
        Assert.Equal("ППД-001 Water Injection Pump", call.Equipment);
        Assert.Equal(1, call.Quantity);
        Assert.Equal("High", call.Priority);
        Assert.Equal("procurement", created.OrderType);
    }
}
