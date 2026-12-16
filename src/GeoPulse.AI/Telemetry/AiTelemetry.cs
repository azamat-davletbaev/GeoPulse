using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace GeoPulse.AI.Telemetry
{
    /// <summary>
    /// Единая точка наблюдаемости RAG/LLM/MCP: <see cref="System.Diagnostics.Metrics.Meter"/> и
    /// <see cref="ActivitySource"/> с именем <c>GeoPulse.AI</c>. Метрики автоматически попадают в
    /// Prometheus (prometheus-net) и OpenTelemetry-трейсинг, настроенные в WebAPI.
    /// </summary>
    /// <remarks>
    /// Инструменты:
    /// <list type="bullet">
    /// <item><description><c>geopulse_rag_request_duration_seconds</c> — Histogram, e2e латентность /ask;</description></item>
    /// <item><description><c>geopulse_rag_step_duration_seconds</c> — Histogram с тегом <c>step</c>
    /// (embedding, qdrant, llm, mcp_tool);</description></item>
    /// <item><description><c>geopulse_rag_top_score</c> — Histogram топового cosine score выдачи;</description></item>
    /// <item><description><c>geopulse_rag_requests_total</c> — Counter с тегом <c>mode</c>
    /// (grounded, fallback, error);</description></item>
    /// <item><description><c>geopulse_llm_tokens_total</c> — Counter с тегом <c>type</c> (input, output);</description></item>
    /// <item><description><c>geopulse_mcp_tool_calls_total</c> — Counter с тегами <c>tool</c>, <c>status</c>
    /// (ok, error).</description></item>
    /// </list>
    /// </remarks>
    public static class AiTelemetry
    {
        /// <summary>Имя источника метрик и трейсинга.</summary>
        public const string SourceName = "GeoPulse.AI";

        /// <summary>Источник activity-спанов для распределённого трейсинга RAG/LLM/MCP.</summary>
        public static readonly ActivitySource ActivitySource = new(SourceName);

        private static readonly Meter Meter = new(SourceName);

        private static readonly Histogram<double> RagRequestDuration = Meter.CreateHistogram<double>(
            "geopulse_rag_request_duration_seconds",
            unit: "s",
            description: "End-to-end latency of /api/documents/ask (seconds).");

        private static readonly Histogram<double> RagStepDuration = Meter.CreateHistogram<double>(
            "geopulse_rag_step_duration_seconds",
            unit: "s",
            description: "Latency of a RAG/LLM/MCP step (tag: step).");

        private static readonly Histogram<double> RagTopScore = Meter.CreateHistogram<double>(
            "geopulse_rag_top_score",
            unit: "score",
            description: "Top retrieved cosine similarity score from Qdrant.");

        private static readonly Counter<long> RagRequests = Meter.CreateCounter<long>(
            "geopulse_rag_requests_total",
            unit: "{requests}",
            description: "Number of RAG /ask requests by mode (tag: mode).");

        private static readonly Counter<long> LlmTokens = Meter.CreateCounter<long>(
            "geopulse_llm_tokens_total",
            unit: "{tokens}",
            description: "LLM token usage by type (tag: type).");

        private static readonly Counter<long> McpToolCalls = Meter.CreateCounter<long>(
            "geopulse_mcp_tool_calls_total",
            unit: "{calls}",
            description: "MCP tool invocations by tool and status (tags: tool, status).");

        /// <summary>Записывает e2e длительность обработки запроса /ask.</summary>
        public static void RecordRagRequest(double seconds) =>
            RagRequestDuration.Record(Math.Max(0, seconds));

        /// <summary>Записывает длительность шага RAG/LLM/MCP с тегом <paramref name="step"/>.</summary>
        public static void RecordStep(string step, double seconds) =>
            RagStepDuration.Record(Math.Max(0, seconds), new KeyValuePair<string, object?>("step", step));

        /// <summary>Записывает топовый score выдачи Qdrant.</summary>
        public static void RecordTopScore(double score) => RagTopScore.Record(score);

        /// <summary>Инкрементирует счётчик запросов /ask с тегом <paramref name="mode"/>.</summary>
        public static void IncrementRagRequests(string mode) =>
            RagRequests.Add(1, new KeyValuePair<string, object?>("mode", mode));

        /// <summary>Добавляет usage токенов LLM (input/output).</summary>
        public static void AddLlmTokens(long? inputTokens, long? outputTokens)
        {
            if (inputTokens is { } input && input > 0)
            {
                LlmTokens.Add(input, new KeyValuePair<string, object?>("type", "input"));
            }

            if (outputTokens is { } output && output > 0)
            {
                LlmTokens.Add(output, new KeyValuePair<string, object?>("type", "output"));
            }
        }

        /// <summary>Инкрементирует счётчик вызовов MCP-инструмента (теги tool, status).</summary>
        public static void IncrementMcpToolCall(string tool, string status) =>
            McpToolCalls.Add(
                1,
                new KeyValuePair<string, object?>("tool", tool),
                new KeyValuePair<string, object?>("status", status));

        /// <summary>Стартует activity-спан (null, если слушателей нет — безопасно для вызовов).</summary>
        public static Activity? StartActivity(string name) => ActivitySource.StartActivity(name);

        /// <summary>
        /// Гарантирует инициализацию статического <see cref="Meter"/> и публикацию инструментов
        /// (вызывать после подключения слушателя, например prometheus-net MeterAdapter).
        /// </summary>
        public static void EnsureInitialized()
        {
            _ = ActivitySource;
        }
    }
}
