using System.Diagnostics.Metrics;
using System.Text;
using GeoPulse.WebAPI.Observability;

namespace GeoPulse.Tests.Unit;

/// <summary>
/// Проверяет, что мост GeoPulseMeterBridge экспонирует метрики Meter("GeoPulse.AI")
/// в prometheus-net с точными именами и метками (как ожидают запросы Grafana).
/// </summary>
public sealed class AiMetricsPrometheusBridgeTests
{
    [Fact]
    public async Task Bridge_ExposesExactPrometheusNamesAndLabels()
    {
        var registry = Prometheus.Metrics.NewCustomRegistry();
        var factory = Prometheus.Metrics.WithCustomRegistry(registry);
        const string meterName = "GeoPulse.AI.BridgeTest";

        using var bridge = new GeoPulseMeterBridge(factory, meterName);
        using var meter = new Meter(meterName);
        var request = meter.CreateHistogram<double>("geopulse_rag_request_duration_seconds", unit: "s");
        var step = meter.CreateHistogram<double>("geopulse_rag_step_duration_seconds", unit: "s");
        var topScore = meter.CreateHistogram<double>("geopulse_rag_top_score");
        var requests = meter.CreateCounter<long>("geopulse_rag_requests_total");
        var tokens = meter.CreateCounter<long>("geopulse_llm_tokens_total");
        var toolCalls = meter.CreateCounter<long>("geopulse_mcp_tool_calls_total");

        request.Record(0.25);
        step.Record(0.1, new KeyValuePair<string, object?>("step", "llm"));
        topScore.Record(0.8);
        requests.Add(1, new KeyValuePair<string, object?>("mode", "grounded"));
        tokens.Add(100, new KeyValuePair<string, object?>("type", "input"));
        toolCalls.Add(
            1,
            new KeyValuePair<string, object?>("tool", "get_wells_by_field"),
            new KeyValuePair<string, object?>("status", "ok"));

        using var stream = new MemoryStream();
        await registry.CollectAndExportAsTextAsync(stream);
        var text = Encoding.UTF8.GetString(stream.ToArray());

        Assert.Contains("geopulse_rag_request_duration_seconds_bucket", text);
        Assert.Contains("geopulse_rag_step_duration_seconds_bucket", text);
        Assert.Contains("geopulse_rag_top_score_bucket", text);
        Assert.Contains("geopulse_rag_requests_total", text);
        Assert.Contains("geopulse_llm_tokens_total", text);
        Assert.Contains("geopulse_mcp_tool_calls_total", text);
        Assert.Contains("step=\"llm\"", text);
        Assert.Contains("mode=\"grounded\"", text);
        Assert.Contains("type=\"input\"", text);
        Assert.Contains("status=\"ok\"", text);
    }
}

