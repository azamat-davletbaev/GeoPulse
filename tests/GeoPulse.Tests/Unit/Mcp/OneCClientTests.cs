using System.Net;
using System.Text;

namespace GeoPulse.Tests.Unit.Mcp;

/// <summary>
/// Юнит-тесты 1C OData-клиента и mock-провайдера: GET, allow-list, $top=20, 5s timeout,
/// Basic/Bearer auth, ограничения $top/таймаута.
/// </summary>
public sealed class OneCClientTests
{
    private const string StockJson =
        "{\"value\":[{\"Code\":\"ЭЦН-5-35-1200\",\"Description\":\"ЭЦН\",\"Category\":\"ESP\"," +
        "\"Unit\":\"шт\",\"Quantity\":6,\"Reserved\":1,\"Warehouse\":\"A\",\"WellOrField\":\"VOLVE\"}]}";

    private sealed class CapturingHandler : HttpMessageHandler
    {
        private readonly string _json;

        public CapturingHandler(string json) => _json = json;

        public HttpRequestMessage? LastRequest { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastRequest = request;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_json, Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class FakeHttpClientFactory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;

        public FakeHttpClientFactory(HttpMessageHandler handler) => _handler = handler;

        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
    }

    [Fact]
    public async Task WarehouseStock_BuildsODataGetWithTop20AndBasicAuth()
    {
        var handler = new CapturingHandler(StockJson);
        var options = new OneCOptions
        {
            BaseUrl = "http://1c/erp/odata/standard.odata",
            Username = "user",
            Password = "pass"
        };
        var client = new OneCClient(
            new FakeHttpClientFactory(handler),
            options,
            NullLogger<OneCClient>.Instance);

        var items = await client.GetWarehouseStockAsync("ESP", "VOLVE");

        var item = Assert.Single(items);
        Assert.Equal("ESP", item.Category);
        Assert.Equal(6, item.Quantity);
        Assert.Equal("VOLVE", item.WellOrField);

        var request = Assert.IsType<HttpRequestMessage>(handler.LastRequest);
        Assert.Equal(HttpMethod.Get, request.Method);
        var url = request.RequestUri!.ToString();
        Assert.Contains("Catalog_WarehouseStock", url);
        Assert.Contains("$top=20", url);
        Assert.Contains("$select=", url);
        Assert.Contains("$filter=", url);
        Assert.Equal("Basic", request.Headers.Authorization!.Scheme);
    }

    [Fact]
    public async Task MaintenanceOrders_UsesBearerTokenAndAllowListedEntity()
    {
        const string json =
            "{\"value\":[{\"Number\":\"TP-1\",\"Date\":\"2026-11-18\",\"OrderType\":\"workover\"," +
            "\"Status\":\"Open\",\"WellOrField\":\"VOLVE\",\"Equipment\":\"ESP\",\"Quantity\":1,\"Priority\":\"High\"}]}";
        var handler = new CapturingHandler(json);
        var options = new OneCOptions { BaseUrl = "http://1c/odata", Token = "secret" };
        var client = new OneCClient(
            new FakeHttpClientFactory(handler),
            options,
            NullLogger<OneCClient>.Instance);

        var orders = await client.GetMaintenanceOrdersAsync("VOLVE", "Open");

        var order = Assert.Single(orders);
        Assert.Equal("TP-1", order.Number);
        Assert.Equal("workover", order.OrderType);

        var request = handler.LastRequest!;
        Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
        Assert.Contains("Document_MaintenanceOrder", request.RequestUri!.ToString());
    }

    [Fact]
    public async Task MaintenanceOrders_EscapesSingleQuoteInFilter()
    {
        var handler = new CapturingHandler("{\"value\":[]}");
        var options = new OneCOptions { BaseUrl = "http://1c/odata" };
        var client = new OneCClient(
            new FakeHttpClientFactory(handler),
            options,
            NullLogger<OneCClient>.Instance);

        await client.GetMaintenanceOrdersAsync("O'Brien", null);

        var url = Uri.UnescapeDataString(handler.LastRequest!.RequestUri!.ToString());
        Assert.Contains("WellOrField eq 'O''Brien'", url);
    }

    [Fact]
    public void EntityAllowList_BlocksUnknownEntities()
    {
        Assert.True(OneCClient.IsEntityAllowed("Catalog_WarehouseStock"));
        Assert.True(OneCClient.IsEntityAllowed("Document_MaintenanceOrder"));
        Assert.False(OneCClient.IsEntityAllowed("Catalog_Users"));
        Assert.Equal(2, OneCClient.AllowedEntitySets.Count);
    }

    [Fact]
    public void Options_ClampTopAndTimeout()
    {
        var high = new OneCOptions { Top = 500, TimeoutSeconds = 99 };
        Assert.Equal(20, high.EffectiveTop);
        Assert.Equal(TimeSpan.FromSeconds(5), high.EffectiveTimeout);
        Assert.True(high.IsConfigured is false);

        var low = new OneCOptions { Top = 0, TimeoutSeconds = 0, BaseUrl = "http://1c/odata" };
        Assert.Equal(1, low.EffectiveTop);
        Assert.Equal(TimeSpan.FromSeconds(1), low.EffectiveTimeout);
        Assert.True(low.IsConfigured);
    }

    [Fact]
    public async Task MockClient_ReturnsExactVolveStockItems()
    {
        var mock = new MockOneCClient();

        var stock = await mock.GetWarehouseStockAsync(null, "VOLVE");

        Assert.Equal(3, stock.Count);
        Assert.All(stock, item => Assert.Equal("VOLVE", item.WellOrField));
        Assert.All(stock, item => Assert.Equal("Склад А (Волга)", item.Warehouse));

        var pump = Assert.Single(stock, item => item.Code == "ППД-001");
        Assert.Equal(0, pump.Quantity);

        var gasLift = Assert.Single(stock, item => item.Code == "ГЛК-001");
        Assert.Equal(3, gasLift.Quantity);

        var wellhead = Assert.Single(stock, item => item.Code == "УЗ-001");
        Assert.Equal(2, wellhead.Quantity);
    }

    [Fact]
    public async Task MockClient_CreateMaintenanceOrder_PersistsDraftAndIsListed()
    {
        var mock = new MockOneCClient();

        var created = await mock.CreateMaintenanceOrderAsync(
            "procurement", "VOLVE / 15/9-F-5", "ППД-001 Water Injection Pump", 1, "High");

        Assert.Equal("procurement", created.OrderType);
        Assert.Equal("Черновик", created.Status);
        Assert.Equal("VOLVE / 15/9-F-5", created.WellOrField);
        Assert.Equal("ППД-001 Water Injection Pump", created.Equipment);
        Assert.Equal(1, created.Quantity);
        Assert.StartsWith("ЗК-", created.Number, StringComparison.Ordinal);

        var orders = await mock.GetMaintenanceOrdersAsync("15/9-F-5", "Черновик");
        var draft = Assert.Single(orders, order => order.Number == created.Number);
        Assert.Equal("procurement", draft.OrderType);
    }

    [Fact]
    public async Task MockClient_CreateMaintenanceOrder_IsThreadSafeUnderConcurrency()
    {
        var mock = new MockOneCClient();

        var creations = Enumerable.Range(0, 16)
            .Select(index => mock.CreateMaintenanceOrderAsync(
                index % 2 == 0 ? "issue" : "procurement",
                "VOLVE",
                $"Item-{index}",
                1,
                "High"))
            .ToArray();
        var created = await Task.WhenAll(creations);

        Assert.Equal(16, created.Length);
        Assert.Equal(16, created.Select(order => order.Number).Distinct().Count());
        Assert.All(created, order => Assert.Equal("Черновик", order.Status));

        var drafts = await mock.GetMaintenanceOrdersAsync("VOLVE", "Черновик");
        Assert.Equal(16, drafts.Count(order => order.Status == "Черновик"));
    }
}
