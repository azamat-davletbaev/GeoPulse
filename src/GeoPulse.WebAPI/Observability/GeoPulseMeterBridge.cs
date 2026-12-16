using System.Diagnostics.Metrics;
using GeoPulse.AI.Telemetry;
using Prometheus;

namespace GeoPulse.WebAPI.Observability
{
    /// <summary>
    /// Мост <c>System.Diagnostics.Metrics.Meter("GeoPulse.AI")</c> → prometheus-net (<c>/metrics</c>)
    /// с точными именами метрик. Встроенный prometheus-net MeterAdapter добавляет префикс имени
    /// Meter (<c>geopulse_ai_...</c>), поэтому используется собственный <see cref="MeterListener"/>
    /// с явным маппингом имён инструментов AiTelemetry на Prometheus-метрики.
    /// </summary>
    public sealed class GeoPulseMeterBridge : IDisposable
    {
        private const string RequestDurationName = "geopulse_rag_request_duration_seconds";
        private const string StepDurationName = "geopulse_rag_step_duration_seconds";
        private const string TopScoreName = "geopulse_rag_top_score";
        private const string RagRequestsName = "geopulse_rag_requests_total";
        private const string LlmTokensName = "geopulse_llm_tokens_total";
        private const string McpToolCallsName = "geopulse_mcp_tool_calls_total";

        private readonly MeterListener _listener = new();
        private readonly string _meterName;
        private readonly Histogram _requestDuration;
        private readonly Histogram _stepDuration;
        private readonly Histogram _topScore;
        private readonly Counter _ragRequests;
        private readonly Counter _llmTokens;
        private readonly Counter _mcpToolCalls;

        /// <summary>Конструктор: создаёт Prometheus-метрики и подписывается на Meter.</summary>
        /// <param name="factory">Фабрика метрик (в проде — <c>Prometheus.Metrics.DefaultFactory</c>).</param>
        /// <param name="meterName">Имя Meter; по умолчанию <see cref="AiTelemetry.SourceName"/>.</param>
        public GeoPulseMeterBridge(IMetricFactory factory, string? meterName = null)
        {
            ArgumentNullException.ThrowIfNull(factory);
            _meterName = string.IsNullOrWhiteSpace(meterName) ? AiTelemetry.SourceName : meterName;

            _requestDuration = factory.CreateHistogram(
                RequestDurationName, "End-to-end latency of /api/documents/ask (seconds).");
            _stepDuration = factory.CreateHistogram(
                StepDurationName, "Latency of a RAG/LLM/MCP step (seconds).", new[] { "step" });
            _topScore = factory.CreateHistogram(
                TopScoreName, "Top retrieved cosine similarity score from Qdrant.");
            _ragRequests = factory.CreateCounter(
                RagRequestsName, "Number of RAG /ask requests by mode.", new[] { "mode" });
            _llmTokens = factory.CreateCounter(
                LlmTokensName, "LLM token usage by type.", new[] { "type" });
            _mcpToolCalls = factory.CreateCounter(
                McpToolCallsName, "MCP tool invocations by tool and status.", new[] { "tool", "status" });

            _listener.InstrumentPublished = OnInstrumentPublished;
            _listener.SetMeasurementEventCallback<double>(OnDoubleRecorded);
            _listener.SetMeasurementEventCallback<long>(OnLongRecorded);
            _listener.Start();
        }

        private void OnInstrumentPublished(Instrument instrument, MeterListener listener)
        {
            if (!string.Equals(instrument.Meter.Name, _meterName, StringComparison.Ordinal))
            {
                return;
            }

            if (instrument.Name is RequestDurationName or StepDurationName or TopScoreName
                or RagRequestsName or LlmTokensName or McpToolCallsName)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        }

        private void OnDoubleRecorded(
            Instrument instrument,
            double measurement,
            ReadOnlySpan<KeyValuePair<string, object?>> tags,
            object? state)
        {
            switch (instrument.Name)
            {
                case RequestDurationName:
                    _requestDuration.Observe(measurement);
                    break;
                case StepDurationName:
                    _stepDuration.WithLabels(GetTag(tags, "step")).Observe(measurement);
                    break;
                case TopScoreName:
                    _topScore.Observe(measurement);
                    break;
            }
        }

        private void OnLongRecorded(
            Instrument instrument,
            long measurement,
            ReadOnlySpan<KeyValuePair<string, object?>> tags,
            object? state)
        {
            switch (instrument.Name)
            {
                case RagRequestsName:
                    _ragRequests.WithLabels(GetTag(tags, "mode")).Inc(measurement);
                    break;
                case LlmTokensName:
                    _llmTokens.WithLabels(GetTag(tags, "type")).Inc(measurement);
                    break;
                case McpToolCallsName:
                    _mcpToolCalls.WithLabels(GetTag(tags, "tool"), GetTag(tags, "status")).Inc(measurement);
                    break;
            }
        }

        private static string GetTag(ReadOnlySpan<KeyValuePair<string, object?>> tags, string key)
        {
            foreach (var tag in tags)
            {
                if (string.Equals(tag.Key, key, StringComparison.Ordinal))
                {
                    return tag.Value?.ToString() ?? string.Empty;
                }
            }

            return string.Empty;
        }

        /// <inheritdoc />
        public void Dispose() => _listener.Dispose();
    }
}
