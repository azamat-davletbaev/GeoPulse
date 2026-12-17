using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using GeoPulse.AI.Telemetry;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace GeoPulse.AI
{
    /// <summary>
    /// Переписывает follow-up вопрос в один самодостаточный английский поисковый запрос через
    /// <see cref="IChatClient"/>. Английский запрос матчится и с мультиязычной <c>bge-m3</c>,
    /// и с англоязычным cross-encoder реранкером; коды скважин (<c>15/9-F-12</c>, <c>25/11-8</c>),
    /// номера лицензий и имена месторождений сохраняются без изменений. При таймауте
    /// &lt;= <see cref="AiRagOptions.QueryRewriteTimeoutSeconds"/> с, пустом ответе или исключении
    /// возвращается исходный вопрос — нулевой риск деградации RAG при сбое переписывания.
    /// Инструментировано спаном <c>rag.query_rewrite</c> и шагом
    /// <c>geopulse_rag_step_duration_seconds{step="query_rewrite"}</c>.
    /// </summary>
    public sealed class LlmQueryRewriter : IQueryRewriter
    {
        private const int MaxHistoryTurns = 4;
        private const int MaxTurnChars = 400;
        private const int MaxOutputTokens = 128;

        private const string SystemPrompt =
            "You rewrite a follow-up question from an oil & gas chat into ONE self-contained " +
            "English search query for a document retrieval system.\n" +
            "RULES:\n" +
            "1. Output ONLY the rewritten search query on a single line: no quotes, no labels, " +
            "no explanations.\n" +
            "2. Make the query fully self-contained: resolve pronouns and references using the " +
            "dialogue history and field context (e.g. 'it', 'this well', 'there' -> the actual " +
            "field, well or licence name).\n" +
            "3. Preserve ALL wellbore codes (e.g. 15/9-F-12, 25/11-8, 17/4-1), production licence " +
            "numbers (e.g. 1174 S, PL 1283) and field names EXACTLY as written — never translate, " +
            "reformat, split or drop them.\n" +
            "4. Translate the key technical terms into English (reservoir, discovery, development, " +
            "production, drilling, geology, licence) so English documents match.\n" +
            "5. Never answer the question and never add facts that are not present in the question " +
            "or the history.";

        private static readonly Regex ThinkBlock = new(
            "<think>.*?</think>",
            RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex Whitespace = new(
            @"\s+",
            RegexOptions.Compiled);

        private readonly IChatClient _chat;
        private readonly AiRagOptions _options;
        private readonly ILogger<LlmQueryRewriter> _logger;

        /// <summary>Конструктор.</summary>
        /// <param name="chat">Чат-клиент для переписывания (вызывается без инструментов).</param>
        /// <param name="options">Настройки Advanced RAG (таймаут переписывания).</param>
        /// <param name="logger">Логгер.</param>
        public LlmQueryRewriter(
            IChatClient chat,
            AiRagOptions options,
            ILogger<LlmQueryRewriter> logger)
        {
            _chat = chat;
            _options = options;
            _logger = logger;
        }

        /// <inheritdoc />
        public async Task<string> RewriteAsync(
            string question,
            IReadOnlyList<ChatTurn>? history,
            string? field,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(question))
            {
                return question;
            }

            var start = Stopwatch.GetTimestamp();
            using var activity = AiTelemetry.StartActivity("rag.query_rewrite");
            try
            {
                var messages = BuildMessages(question, history, field);
                var chatOptions = new ChatOptions
                {
                    MaxOutputTokens = MaxOutputTokens,
                    // Без инструментов: function invocation не запускается, переписывание дешёвое.
                    Tools = null
                };

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, _options.QueryRewriteTimeoutSeconds)));

                var response = await _chat.GetResponseAsync(messages, chatOptions, timeoutCts.Token);
                var rewritten = Normalize(response.Text);
                if (string.IsNullOrWhiteSpace(rewritten))
                {
                    activity?.SetTag("query_rewrite.fallback", true);
                    return question;
                }

                activity?.SetTag("query_rewrite.fallback", false);
                activity?.SetTag("query_rewrite.length", rewritten.Length);
                return rewritten;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Истёк таймаут переписывания (не отмена запроса клиентом) — ищем по оригиналу.
                _logger.LogDebug(
                    "Переписывание запроса превысило таймаут {Seconds} с — используется исходный вопрос.",
                    _options.QueryRewriteTimeoutSeconds);
                activity?.SetTag("query_rewrite.fallback", true);
                return question;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Переписывание запроса не удалось — используется исходный вопрос «{Question}».",
                    question);
                activity?.SetTag("query_rewrite.fallback", true);
                return question;
            }
            finally
            {
                AiTelemetry.RecordStep("query_rewrite", Stopwatch.GetElapsedTime(start).TotalSeconds);
            }
        }

        private static List<ChatMessage> BuildMessages(
            string question,
            IReadOnlyList<ChatTurn>? history,
            string? field)
        {
            var builder = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(field))
            {
                builder.Append("Field context: ").Append(field.Trim()).Append('\n');
            }

            if (history is { Count: > 0 })
            {
                builder.Append("Dialogue history (most recent last):\n");
                foreach (var turn in history.TakeLast(MaxHistoryTurns))
                {
                    if (string.IsNullOrWhiteSpace(turn.Text))
                    {
                        continue;
                    }

                    var role = string.Equals(turn.Role, "assistant", StringComparison.OrdinalIgnoreCase)
                        ? "Assistant"
                        : "User";
                    builder.Append(role).Append(": ").Append(Truncate(turn.Text.Trim(), MaxTurnChars)).Append('\n');
                }
            }

            builder.Append("Follow-up question: ").Append(question.Trim()).Append('\n');
            builder.Append("Rewritten search query:");

            return new List<ChatMessage>
            {
                new(ChatRole.System, SystemPrompt),
                new(ChatRole.User, builder.ToString())
            };
        }

        private static string Normalize(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return string.Empty;
            }

            // У thinking-моделей (qwen3) ответ может начинаться с блока <think>...</think>.
            var cleaned = ThinkBlock.Replace(text, string.Empty);
            if (cleaned.Contains("<think>", StringComparison.OrdinalIgnoreCase))
            {
                // Незакрытый блок размышлений (ответ обрезан по лимиту токенов) — доверять нельзя.
                return string.Empty;
            }

            cleaned = Whitespace.Replace(cleaned, " ").Trim();
            cleaned = cleaned.Trim('"', '\'', '`').Trim();
            return cleaned;
        }

        private static string Truncate(string text, int maxChars) =>
            text.Length <= maxChars ? text : text[..maxChars].TrimEnd() + "…";
    }
}
