using System.Diagnostics;
using GeoPulse.AI.Telemetry;

namespace GeoPulse.Mcp.Telemetry
{
    /// <summary>
    /// Обёртка вызова MCP-инструмента: пишет step-метрику <c>mcp_tool</c> и счётчик
    /// <c>geopulse_mcp_tool_calls_total{tool,status}</c> (ok/error) в общую телеметрию GeoPulse.AI.
    /// </summary>
    internal static class McpToolTelemetry
    {
        /// <summary>Выполняет действие инструмента с записью телеметрии длительности и статуса.</summary>
        public static async Task<T> InvokeAsync<T>(
            string tool,
            Func<CancellationToken, Task<T>> action,
            CancellationToken cancellationToken)
        {
            var start = Stopwatch.GetTimestamp();
            try
            {
                var result = await action(cancellationToken).ConfigureAwait(false);
                AiTelemetry.IncrementMcpToolCall(tool, "ok");
                return result;
            }
            catch
            {
                AiTelemetry.IncrementMcpToolCall(tool, "error");
                throw;
            }
            finally
            {
                AiTelemetry.RecordStep("mcp_tool", Stopwatch.GetElapsedTime(start).TotalSeconds);
            }
        }
    }
}
