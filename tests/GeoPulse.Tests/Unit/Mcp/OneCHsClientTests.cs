using System.Net;
using System.Text;

namespace GeoPulse.Tests.Unit.Mcp;

/// <summary>
/// Юнит-тесты HTTP-сервиса 1C (<c>/hs/</c>): GET /stock, GET /orders, POST /orders (непроведённые
/// черновики «Черновик»), клиентская фильтрация; в OData-режиме создание черновика запрещено.
/// </summary>
public sealed class OneCHsClientTests
{
    private const string StockJson =
        "{\"value\":[" +
        "{\"Code\":\"ППД-001\",\"Description\":\"Water Injection Pump\",\"Category\":\"pumps\",\"Unit\":\"шт\",\"Quantity\":0,\"Reserved\":0,\"Warehouse\":\"Склад А (Волга)\",\"WellOrField\":\"VOLVE\"}," +
        "{\"Code\":\"ГЛК-001\",\"Description\":\"Gas Lift Valve\",\"Category\":\"valves\",\"Unit\":\"шт\",\"Quantity\":3,\"Reserved\":0,\"Warehouse\":\"Склад А (Волга)\",\"WellOrField\":\"VOLVE\"}," +
        "{\"Code\":\"УЗ-001\",\"Description\":\"Wellhead Valve\",\"Category\":\"valves\",\"Unit\":\"шт\",\"Quantity\":2,\"Reserved\":0,\"Warehouse\":\"Склад А (Волга)\",\"WellOrField\":\"VOLVE\"}]}";

    private const string OrdersJson =
        "{\"value\":[" +
        "{\"Number\":\"ЗК-000158\",\"Date\":\"2026-12-17\",\"OrderType\":\"issue\",\"Status\":\"Черновик\",\"WellOrField\":\"VOLVE / 15/9-F-5\",\"Equipment\":\"УЗ-001\",\"Quantity\":1,\"Priority\":\"High\",\"Posted\":false}," +
        "{\"Number\":\"ТР-000421\",\"Date\":\"2026-11-18\",\"OrderType\":\"workover\",\"Status\":\"ВРаботе\",\"WellOrField\":\"VOLVE / 15/9-F-12\",\"Equipment\":\"Замена ЭЦН\",\"Quantity\":1,\"Priority\":\"Высокий\",\"Posted\":true}]}";

    private const string CreatedOrderJson =
        "{\"Number\":\"ЗК-000159\",\"Date\":\"2026-12-17\",\"Status\":\"Черновик\",\"Posted\":false}";

    private const string RootStockArrayJson =
        "[" +
        "{\"Code\":\"ППД-001\",\"Description\":\"Water Injection Pump\",\"Category\":\"pumps\",\"Unit\":\"шт\",\"Quantity\":0,\"Reserved\":0,\"Warehouse\":\"Склад А (Волга)\",\"WellOrField\":\"VOLVE\"}," +
        "{\"Code\":\"УЗ-001\",\"Description\":\"Wellhead Valve\",\"Category\":\"valves\",\"Unit\":\"шт\",\"Quantity\":2,\"Reserved\":0,\"Warehouse\":\"Склад А (Волга)\",\"WellOrField\":\"VOLVE\"}]";

    private const string RootOrdersArrayJson =
        "[" +
        "{\"Number\":\"ЗК-000158\",\"Date\":\"2026-12-17\",\"OrderType\":\"issue\",\"Status\":\"Черновик\",\"WellOrField\":\"VOLVE / 15/9-F-5\",\"Equipment\":\"УЗ-001\",\"Quantity\":1,\"Priority\":\"High\"}]";

    private sealed class CapturingHandler : HttpMessageHandler
    {
        private readonly string _json;

        public CapturingHandler(string json) => _json = json;

        public HttpRequestMessage? LastRequest { get; private set; }

        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastRequest = request;
            LastBody = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_json, Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed class FakeHttpClientFactory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;

        public FakeHttpClientFactory(HttpMessageHandler handler) => _handler = handler;

        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        private readonly Exception _exception;

        public ThrowingHandler(Exception exception) => _exception = exception;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(_exception);
    }

    private static OneCClient CreateClient(string baseUrl, HttpMessageHandler handler) =>
        new(new FakeHttpClientFactory(handler), new OneCOptions { BaseUrl = baseUrl }, NullLogger<OneCClient>.Instance);

    [Fact]
    public async Task HsStock_UsesStockEndpointAndFiltersClientSide()
    {
        var handler = new CapturingHandler(StockJson);
        var client = CreateClient("http://localhost:8089/geopulse_erp/hs/geopulse", handler);

        var stock = await client.GetWarehouseStockAsync("valves", "VOLVE");

        Assert.Equal(2, stock.Count);
        Assert.All(stock, item => Assert.Equal("valves", item.Category));

        var request = handler.LastRequest!;
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("http://localhost:8089/geopulse_erp/hs/geopulse/stock", request.RequestUri!.ToString());
        Assert.DoesNotContain("$filter", request.RequestUri!.ToString());
    }

    [Fact]
    public async Task HsOrders_UsesOrdersEndpointAndFiltersClientSide()
    {
        var handler = new CapturingHandler(OrdersJson);
        var client = CreateClient("http://localhost:8089/geopulse_erp/hs/geopulse", handler);

        var orders = await client.GetMaintenanceOrdersAsync("15/9-F-5", null);

        var order = Assert.Single(orders);
        Assert.Equal("ЗК-000158", order.Number);
        Assert.Equal("Черновик", order.Status);
        Assert.Equal(
            "http://localhost:8089/geopulse_erp/hs/geopulse/orders",
            handler.LastRequest!.RequestUri!.ToString());
    }

    [Fact]
    public async Task HsCreateMaintenanceOrder_PostsUnpostedDraft()
    {
        var handler = new CapturingHandler(CreatedOrderJson);
        var client = CreateClient("http://localhost:8089/geopulse_erp/hs/geopulse", handler);

        var created = await client.CreateMaintenanceOrderAsync(
            "procurement", "VOLVE / 15/9-F-5", "ППД-001 Water Injection Pump", 1, "High");

        Assert.Equal("ЗК-000159", created.Number);
        Assert.Equal("procurement", created.OrderType);
        Assert.Equal("Черновик", created.Status);
        Assert.Equal("VOLVE / 15/9-F-5", created.WellOrField);
        Assert.Equal("ППД-001 Water Injection Pump", created.Equipment);

        var request = handler.LastRequest!;
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("http://localhost:8089/geopulse_erp/hs/geopulse/orders", request.RequestUri!.ToString());
        Assert.Equal("application/json", request.Content!.Headers.ContentType!.MediaType);

        var body = handler.LastBody!;
        Assert.Contains("\"OrderType\":\"procurement\"", body, StringComparison.Ordinal);
        Assert.Contains("\"Status\":\"Черновик\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Posted\":true", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CreateMaintenanceOrder_ThrowsInODataMode()
    {
        var handler = new CapturingHandler("{}");
        var client = CreateClient("http://1c/erp/odata/standard.odata", handler);

        await Assert.ThrowsAsync<NotSupportedException>(() =>
            client.CreateMaintenanceOrderAsync("issue", "VOLVE", "УЗ-001", 1, "High"));
    }

    [Fact]
    public async Task HsStock_ParsesRootJsonArray()
    {
        var handler = new CapturingHandler(RootStockArrayJson);
        var client = CreateClient("http://localhost:8089/geopulse_erp/hs/geopulse", handler);

        var stock = await client.GetWarehouseStockAsync(null, "VOLVE");

        Assert.Equal(2, stock.Count);
        Assert.Contains(stock, item => item.Code == "ППД-001" && item.Quantity == 0);
        Assert.Contains(stock, item => item.Code == "УЗ-001" && item.Quantity == 2);
    }

    [Fact]
    public async Task HsOrders_ParsesRootJsonArray()
    {
        var handler = new CapturingHandler(RootOrdersArrayJson);
        var client = CreateClient("http://localhost:8089/geopulse_erp/hs/geopulse", handler);

        var orders = await client.GetMaintenanceOrdersAsync("15/9-F-5", null);

        var order = Assert.Single(orders);
        Assert.Equal("ЗК-000158", order.Number);
        Assert.Equal("Черновик", order.Status);
    }

    [Fact]
    public async Task NonHsBaseUrl_UsesODataModeEvenForDockerAlias()
    {
        var handler = new CapturingHandler("{\"value\":[]}");
        var client = CreateClient("http://docker.internal", handler);

        await client.GetMaintenanceOrdersAsync(null, null);

        var url = handler.LastRequest!.RequestUri!.ToString();
        Assert.Contains("Document_MaintenanceOrder", url, StringComparison.Ordinal);
        Assert.DoesNotContain("/orders", url, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetWarehouseStock_WhenHttpFails_ThrowsClearStructuredError()
    {
        var handler = new ThrowingHandler(new HttpRequestException("connection refused"));
        var client = CreateClient("http://localhost:8089/geopulse_erp/hs/geopulse", handler);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.GetWarehouseStockAsync(null, null));

        Assert.Contains("1C недоступна", ex.Message, StringComparison.Ordinal);
        Assert.IsType<HttpRequestException>(ex.InnerException);
    }

    [Fact]
    public async Task GetWarehouseStock_WhenRequestTimesOut_ThrowsClearStructuredTimeoutError()
    {
        var handler = new ThrowingHandler(new TaskCanceledException("timeout"));
        var client = CreateClient("http://localhost:8089/geopulse_erp/hs/geopulse", handler);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.GetWarehouseStockAsync(null, null));

        Assert.Contains("таймаут", ex.Message, StringComparison.Ordinal);
        Assert.IsType<TaskCanceledException>(ex.InnerException);
    }
}
