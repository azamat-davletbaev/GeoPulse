using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;

namespace GeoPulse.Tests.Unit.Mcp;

/// <summary>Регистрация MCP-инструментов: 14 AIFunction и 14 McpServerTool с ожидаемыми именами.</summary>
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
        services.AddSingleton<ISodirCatalogReader>(_ => new FakeSodirCatalogReader());
        services.AddSingleton<IProductionMetricsService, StubMetrics>();
        services.AddSingleton<IProductionForecastService, StubForecast>();
        services.AddGeoPulseMcp(new ConfigurationBuilder().Build());
        return services.BuildServiceProvider();
    }

    [Fact]
    public void AddGeoPulseMcp_RegistersAllFunctionsWithExpectedNames()
    {
        using var provider = BuildProvider();

        var toolSet = provider.GetRequiredService<GeopulseToolSet>();

        Assert.Equal(14, GeopulseToolSet.ToolCount);
        Assert.Equal(GeopulseToolSet.ToolCount, toolSet.Functions.Count);
        Assert.Equal(
            GeopulseToolSet.ToolNames.OrderBy(name => name),
            toolSet.Functions.Select(function => function.Name).OrderBy(name => name));
        Assert.Equal(14, provider.GetServices<AIFunction>().Count());
        Assert.Contains("get_wellbore_info", GeopulseToolSet.ToolNames);
        Assert.Contains("get_licence_info", GeopulseToolSet.ToolNames);
        Assert.Contains("get_sodir_fields_summary", GeopulseToolSet.ToolNames);
        Assert.Contains("get_sodir_licences_summary", GeopulseToolSet.ToolNames);
        Assert.Contains("list_volve_wells", GeopulseToolSet.ToolNames);
        Assert.Contains("get_well_trajectory_summary", GeopulseToolSet.ToolNames);
        Assert.Contains("generate_production_report", GeopulseToolSet.ToolNames);
        Assert.Contains("create_1c_issue_request", GeopulseToolSet.ToolNames);
        Assert.Contains("create_1c_purchase_request", GeopulseToolSet.ToolNames);
    }

    [Fact]
    public void AddGeoPulseMcp_RegistersAllMcpServerTools()
    {
        using var provider = BuildProvider();

        var tools = provider.GetServices<McpServerTool>().ToList();

        Assert.Equal(14, tools.Count);
    }

    [Fact]
    public void AddGeoPulseMcp_MarksFirstTwelveReadOnlyAndCreateToolsNot()
    {
        using var provider = BuildProvider();

        var toolSet = provider.GetRequiredService<GeopulseToolSet>();

        for (var index = 0; index < toolSet.Tools.Count; index++)
        {
            var expectedReadOnly = index < 12;
            var actualReadOnly = toolSet.Tools[index].ProtocolTool.Annotations?.ReadOnlyHint ?? false;
            Assert.Equal(expectedReadOnly, actualReadOnly);
        }

        Assert.Equal("create_1c_issue_request", toolSet.Tools[12].ProtocolTool.Name);
        Assert.False(toolSet.Tools[12].ProtocolTool.Annotations?.ReadOnlyHint ?? false);
        Assert.Equal("create_1c_purchase_request", toolSet.Tools[13].ProtocolTool.Name);
        Assert.False(toolSet.Tools[13].ProtocolTool.Annotations?.ReadOnlyHint ?? false);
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
