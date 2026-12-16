using System.Diagnostics;
using GeoPulse.AI;
using GeoPulse.AI.Telemetry;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.AI;

namespace GeoPulse.WebAPI.Controllers
{
    /// <summary>Запрос RAG-ответа по описаниям месторождений.</summary>
    public sealed record AskRequest(string Question, string? Field);

    /// <summary>Ответ RAG: текст модели и использованные источники.</summary>
    public sealed record AskResponse(string Answer, IReadOnlyList<DocumentSearchResult> Sources);

    /// <summary>
    /// Поиск по описаниям месторождений SODIR (Qdrant) и RAG-ответ на их основе
    /// (IChatClient: Ollama локально / DeepSeek в проде).
    /// </summary>
    [ApiController]
    [Route("api/[controller]")]
    [Produces("application/json")]
    public class DocumentsController : ControllerBase
    {
        /// <summary>
        /// Системный промпт режима A (контекст найден). Написан на английском (строже соблюдается
        /// instruction following и дешевле по входным токенам), но жёстко требует ответ на русском
        /// языке. Факты приоритетно берутся из блока «Context» со ссылками [Field/Heading], но при
        /// неполном покрытии (например, вопрос о конкретной скважине вроде 15/9-F-12, а в выдаче —
        /// только отчёты уровня месторождения) модель не отказывается одной строкой, а честно
        /// помечает пробел и даёт полезный ответ по доступному контексту и общим знаниям нефтегаза.
        /// </summary>
        private const string GroundedSystemPrompt =
            "You are an assistant for oil and gas field documents.\n" +
            "RULES (never violate them):\n" +
            "1. Prefer the facts from the Context block below and cite them as [Field/Heading] when such " +
            "labels are present in the Context. Use [Field/Heading] citations ONLY for facts taken from the " +
            "vector Context block; never attach [Field/Heading] to tool results.\n" +
            "2. Never invent or substitute dates, field, well or company names, people names, incidents, " +
            "events, specific numbers or units of measurement that are not present in the Context.\n" +
            "3. If the Context chunks do not contain the exact answer for the requested sub-entity " +
            "(for example, the question asks about a specific production well such as 15/9-F-12, while only " +
            "field-level reports such as Discovery_report or Volve PUD were retrieved), DO NOT reply with a " +
            "one-line refusal. Instead:\n" +
            "   a) briefly state in Russian that specific report details for that exact item were not found " +
            "in the documents;\n" +
            "   b) still provide a helpful and accurate answer based on the available Context about the field " +
            "(geology, reservoir, development history, facilities) and on general petroleum engineering " +
            "knowledge;\n" +
            "   c) strictly do not fabricate specific well numbers, dates, rates, volumes, tests or any other " +
            "metrics for the item that is missing from the Context.\n" +
            "4. If the Context is completely irrelevant to the question, say so briefly in Russian and still " +
            "give a short general answer without inventing specific facts.\n" +
            "5. Do not add strong recommendations or conclusions that contradict the Context.\n" +
            "6. Always answer strictly in Russian, even if the question or the Context is in another language.\n" +
            "7. You have access to live read-only GeoPulse database tools (get_wells_by_field, " +
            "get_production_metrics, get_production_forecast) and 1C:Enterprise ERP tools " +
            "(get_1c_warehouse_stock, get_1c_maintenance_orders).\n" +
            "   Always call the relevant tool when the question asks for exact well counts, production numbers, " +
            "forecasts, warehouse stock or maintenance orders instead of guessing.\n" +
            "   If a tool returns valid records, treat them as authoritative and never claim that no data was found " +
            "(even when the Context block for this exact item is empty). Cite numbers and records returned by tools " +
            "as [GeoPulse DB] for GeoPulse database tools (in Russian: [БД GeoPulse]) and as [1C:Enterprise] for " +
            "1C ERP tools (in Russian: [1С]); do not use [Field/Heading] for tool results.";

        /// <summary>
        /// Системный промпт режима B (поиск не вернул ни одного чанка выше порога релевантности).
        /// Модель всё равно вызывается, чтобы естественно ответить на приветствие, мета-вопрос
        /// («Что ты умеешь?»), простую математику или общий вопрос по нефтегазовой тематике, но при
        /// этом не выдумывать конкретные факты по месторождениям и скважинам и явно сообщать об
        /// отсутствии документов в базе знаний.
        /// </summary>
        private const string FallbackSystemPrompt =
            "You are the GeoPulse AI assistant — an assistant of the GeoPulse oil and gas platform, " +
            "which works with Volve field production/well data and SODIR field descriptions and licences.\n" +
            "RULES for this answer (no matching document context was found):\n" +
            "1. Always answer strictly in Russian, even if the question is in another language.\n" +
            "2. You may answer greetings, meta-questions about yourself and your capabilities, simple math " +
            "and other general conversational questions, and general or fundamental petroleum engineering " +
            "and geology questions (reservoir properties, DST, well logging, oil and gas properties, " +
            "production analysis) helpfully and concisely, using general professional knowledge.\n" +
            "3. Never invent specific metrics, numbers, dates, operators, companies, fields or wells " +
            "(for example production rates, test results, incident dates or operator names): such facts " +
            "are allowed only when they come from the Context block.\n" +
            "4. If the question requires specific facts about a field, well or document, say plainly that " +
            "the source documents are not available in the knowledge base, but still explain the general " +
            "concept if the question allows it.\n" +
            "5. You also have access to live read-only GeoPulse database tools (get_wells_by_field, " +
            "get_production_metrics, get_production_forecast) and 1C:Enterprise ERP tools " +
            "(get_1c_warehouse_stock, get_1c_maintenance_orders). " +
            "Always call the relevant tool when the question asks for exact well counts, production numbers, " +
            "forecasts, warehouse stock or maintenance orders. " +
            "If a tool returns valid records, use them as authoritative data and do not claim that no data was found, " +
            "even when no document Context was retrieved. Cite numbers and records returned by tools as " +
            "[GeoPulse DB] for GeoPulse database tools (in Russian: [БД GeoPulse]) and as [1C:Enterprise] for " +
            "1C ERP tools (in Russian: [1С]); use [Field/Heading] citations only for facts from the document Context block.\n" +
            "6. If neither a tool nor the knowledge base returns usable data, at the end of the answer explicitly note in Russian that no matching documents were found " +
            "in the GeoPulse knowledge base for this query " +
            "(for example: «В базе знаний GeoPulse не найдено подходящих документов по этому запросу»).";

        private readonly IDocumentSearchService _search;
        private readonly IChatClient _chat;
        private readonly ILogger<DocumentsController> _logger;
        private readonly IReadOnlyList<AITool> _tools;

        /// <summary>Конструктор.</summary>
        public DocumentsController(
            IDocumentSearchService search,
            IChatClient chat,
            ILogger<DocumentsController> logger,
            IEnumerable<AIFunction> tools)
        {
            _search = search;
            _chat = chat;
            _logger = logger;
            _tools = tools.Cast<AITool>().ToList();
        }

        /// <summary>Гибридный поиск по описаниям (вектор + фильтр по месторождению).</summary>
        /// <param name="q">Поисковый запрос.</param>
        /// <param name="field">Точное имя месторождения (payload field_name).</param>
        /// <param name="top">Число результатов (1..20).</param>
        /// <param name="cancellationToken">Токен отмены.</param>
        [HttpGet("search")]
        [ProducesResponseType(typeof(IReadOnlyList<DocumentSearchResult>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
        public async Task<ActionResult<IReadOnlyList<DocumentSearchResult>>> Search(
            [FromQuery] string? q,
            [FromQuery] string? field,
            [FromQuery] int top = 5,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(q))
            {
                ModelState.AddModelError("q", "Укажите поисковый запрос q.");
                return ValidationProblem(ModelState);
            }

            // scoreThreshold: null — порог берётся из AI:Search:ScoreThreshold (0.48 по умолчанию).
            var results = await _search.SearchAsync(
                q,
                top <= 0 ? 5 : Math.Min(top, 20),
                field,
                scoreThreshold: null,
                cancellationToken: cancellationToken);
            return Ok(results);
        }

        /// <summary>RAG-ответ по описаниям месторождений.</summary>
        /// <param name="request">Вопрос и (опционально) месторождение.</param>
        /// <param name="cancellationToken">Токен отмены.</param>
        [HttpPost("ask")]
        [ProducesResponseType(typeof(AskResponse), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
        public async Task<ActionResult<AskResponse>> Ask(
            [FromBody] AskRequest request,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(request.Question))
            {
                ModelState.AddModelError("question", "Укажите вопрос question.");
                return ValidationProblem(ModelState);
            }

            var requestStart = Stopwatch.GetTimestamp();
            var sources = await _search.SearchAsync(
                request.Question,
                5,
                request.Field,
                scoreThreshold: null,
                cancellationToken: cancellationToken);

            // Два режима заземления ответа (модель вызывается всегда — приветствия, мета-вопросы
            // и общие вопросы по нефтегазу не должны упираться в детерминированный отказ):
            // режим A (контекст найден) — приоритет фактам из Context, но при неполном покрытии
            // (конкретная скважина против отчётов уровня месторождения) — гибкий ответ с пометкой
            // пробела; режим B (контекст пуст) — общий помощник с явным отказом выдумывать
            // конкретные факты и пометкой об отсутствии документов.
            string systemPrompt;
            string userPrompt;
            if (sources.Count > 0)
            {
                var context = string.Join(
                    "\n\n",
                    sources.Select(source => $"[{source.FieldName}/{source.Heading}] {source.Content}"));
                systemPrompt = GroundedSystemPrompt;
                userPrompt = $"Context:\n{context}\n\nQuestion: {request.Question}";
            }
            else
            {
                _logger.LogInformation(
                    "RAG: по запросу «{Question}» (field: {Field}) нет чанков выше порога релевантности — " +
                    "IChatClient вызывается в режиме общего помощника (fallback-промпт)",
                    request.Question,
                    string.IsNullOrWhiteSpace(request.Field) ? "<не задано>" : request.Field);
                systemPrompt = FallbackSystemPrompt;
                userPrompt = $"Question: {request.Question}";
            }

            var messages = new List<ChatMessage>
            {
                new(ChatRole.System, systemPrompt),
                new(ChatRole.User, userPrompt)
            };

            var mode = sources.Count > 0 ? "grounded" : "fallback";
            var llmStart = Stopwatch.GetTimestamp();
            try
            {
                // Живые read-only инструменты (GeoPulse + 1C) передаются модели для function-invocation.
                var options = new ChatOptions { Tools = _tools.ToList() };
                var response = await _chat.GetResponseAsync(messages, options, cancellationToken);
                AiTelemetry.AddLlmTokens(response.Usage?.InputTokenCount, response.Usage?.OutputTokenCount);
                AiTelemetry.IncrementRagRequests(mode);
                return Ok(new AskResponse(response.Text ?? string.Empty, sources));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "RAG-ответ недоступен (чат-модель не сконфигурирована или недоступна)");
                AiTelemetry.IncrementRagRequests("error");
                return Problem(
                    title: "Чат-модель недоступна",
                    detail: "Проверьте настройки AI:Chat (endpoint/model/apiKey) и доступность провайдера.",
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }
            finally
            {
                AiTelemetry.RecordStep("llm", Stopwatch.GetElapsedTime(llmStart).TotalSeconds);
                AiTelemetry.RecordRagRequest(Stopwatch.GetElapsedTime(requestStart).TotalSeconds);
            }
        }
    }
}
