using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;

namespace GeoPulse.Tests.Unit.Mcp;

/// <summary>Регистрация MCP-инструментов: 5 AIFunction и 5 McpServerTool с ожидаемыми именами.</summary>
public sealed class McpToolRegistrationTests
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

    private static ServiceProvider BuildProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped<IWellRepository>(_ => new FakeWellRepository());
        services.AddScoped<ISodirWellboreRepository>(_ => new FakeSodirWellboreRepository());
        services.AddSingleton<IProductionMetricsService, StubMetrics>();
        services.AddSingleton<IProductionForecastService, StubForecast>();
        services.AddGeoPulseMcp(new ConfigurationBuilder().Build());
        return services.BuildServiceProvider();
    }

    [Fact]
    public void AddGeoPulseMcp_RegistersFiveFunctionsWithExpectedNames()
    {
        using var provider = BuildProvider();

        var toolSet = provider.GetRequiredService<GeopulseToolSet>();

        Assert.Equal(GeopulseToolSet.ToolCount, toolSet.Functions.Count);
        Assert.Equal(
            GeopulseToolSet.ToolNames.OrderBy(name => name),
            toolSet.Functions.Select(function => function.Name).OrderBy(name => name));
        Assert.Equal(5, provider.GetServices<AIFunction>().Count());
    }

    [Fact]
    public void AddGeoPulseMcp_RegistersFiveMcpServerTools()
    {
        using var provider = BuildProvider();

        var tools = provider.GetServices<McpServerTool>().ToList();

        Assert.Equal(GeopulseToolSet.ToolCount, tools.Count);
    }

    [Fact]
    public void AddGeoPulseMcp_WithEmptyBaseUrl_UsesMockOneCClient()
    {
        using var provider = BuildProvider();

        Assert.IsType<MockOneCClient>(provider.GetRequiredService<IOneCClient>());
    }

    [Fact]
    public void AddGeoPulseMcp_ExposesToolsToMcpServerOptions()
    {
        using var provider = BuildProvider();

        var options = provider.GetRequiredService<IOptions<McpServerOptions>>().Value;

        Assert.NotNull(options.ToolCollection);
        Assert.Equal(GeopulseToolSet.ToolCount, options.ToolCollection.Count);
    }
}
