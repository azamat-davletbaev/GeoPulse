using System.Net;
using System.Text;
using System.Text.Json;

namespace GeoPulse.Tests.Unit.Mcp;

/// <summary>
/// Проверяет, что MCP Streamable HTTP endpoint замаплен именно на /mcp и POST initialize
/// возвращает 200 (а не 404 из-за дефолтного пустого pattern у MapMcp).
/// </summary>
public sealed class McpEndpointRouteTests
{
    private sealed class StubMetrics : IProductionMetricsService
    {
        public Task<ProductionMetrics?> GetVolveWellMetricsAsync(
            int wellId, string wellName, CancellationToken cancellationToken = default) =>
            Task.FromResult<ProductionMetrics?>(null);

        public Task<ProductionMetrics?> GetSodirFieldMetricsAsync(
            string field, CancellationToken cancellationToken = default) =>
            Task.FromResult<ProductionMetrics?>(null);
    }

    private sealed class StubForecast : IProductionForecastService
    {
        public Task<ProductionForecastSummary?> GetForecastAsync(
            int? wellId, string mode, string? cutoffDate, CancellationToken cancellationToken = default) =>
            Task.FromResult<ProductionForecastSummary?>(null);
    }

    [Fact]
    public async Task PostMcp_Initialize_Returns200Not404()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddLogging();
        builder.Services.AddScoped<IWellRepository>(_ => new FakeWellRepository());
        builder.Services.AddScoped<ISodirWellboreRepository>(_ => new FakeSodirWellboreRepository());
        builder.Services.AddSingleton<IProductionMetricsService, StubMetrics>();
        builder.Services.AddSingleton<IProductionForecastService, StubForecast>();
        builder.Services.AddGeoPulseMcp(new ConfigurationBuilder().Build());

        var app = builder.Build();
        app.MapMcp("/mcp");
        await app.StartAsync();

        try
        {
            var client = app.GetTestClient();

            var payload = new
            {
                jsonrpc = "2.0",
                id = 1,
                method = "initialize",
                @params = new
                {
                    protocolVersion = "2025-06-18",
                    capabilities = new { },
                    clientInfo = new { name = "geopulse-test", version = "1.0" }
                }
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };
            request.Headers.Accept.ParseAdd("application/json");
            request.Headers.Accept.ParseAdd("text/event-stream");

            using var response = await client.SendAsync(request);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }
}
