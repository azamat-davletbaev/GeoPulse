using GeoPulse.AI;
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
        /// Детерминированный ответ при пустой выдаче поиска (ни одного чанка выше порога
        /// релевантности). В этом случае модель не вызывается вовсе, поэтому выдумать
        /// инциденты, компании или даты она не может.
        /// </summary>
        private const string NoRelevantSourcesAnswer =
            "По вашему запросу в базе документов не найдено релевантных материалов (ниже порога релевантности). " +
            "Попробуйте переформулировать запрос на английском языке или уточнить месторождение.";

        /// <summary>
        /// Системный промпт RAG. Написан на английском (строже соблюдается instruction following
        /// и дешевле по входным токенам), но жёстко требует ответ на русском языке; факты —
        /// только из блока «Context», внешние знания и выдумывание сущностей запрещены.
        /// </summary>
        private const string SystemPrompt =
            "You are an assistant for oil and gas field documents.\n" +
            "STRICT RULES (never violate them):\n" +
            "1. Use ONLY the facts from the Context block below. Outside knowledge, model memory, " +
            "guesses and assumptions are forbidden.\n" +
            "2. Never invent or substitute dates, field, well or company names, people names, " +
            "incidents, events, numbers or units of measurement that are not present in the Context.\n" +
            "3. If the Context does not contain the answer or the data is insufficient, reply exactly: " +
            "«В предоставленных материалах этой информации нет» — and, if needed, list what is missing.\n" +
            "4. Cite sources as [Field/Section] when such labels are present in the Context.\n" +
            "5. Do not add recommendations, conclusions or opinions that do not follow directly from the Context.\n" +
            "6. Always answer strictly in Russian, even if the question or the Context is in another language.";

        private readonly IDocumentSearchService _search;
        private readonly IChatClient _chat;
        private readonly ILogger<DocumentsController> _logger;

        /// <summary>Конструктор.</summary>
        public DocumentsController(
            IDocumentSearchService search,
            IChatClient chat,
            ILogger<DocumentsController> logger)
        {
            _search = search;
            _chat = chat;
            _logger = logger;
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

            // scoreThreshold: null — порог берётся из AI:Search:ScoreThreshold (0.55 по умолчанию).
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

            var sources = await _search.SearchAsync(
                request.Question,
                5,
                request.Field,
                scoreThreshold: null,
                cancellationToken: cancellationToken);

            // Guardrail против галлюцинаций: при пустой выдаче Qdrant модель НЕ вызывается.
            // Пустой контекст провоцирует fabricate-ответы (выдуманные инциденты и компании),
            // поэтому клиент получает детерминированный отказ с пустым списком источников.
            if (sources.Count == 0)
            {
                _logger.LogWarning(
                    "RAG: по запросу «{Question}» (field: {Field}) нет чанков выше порога релевантности — " +
                    "IChatClient не вызывается",
                    request.Question,
                    string.IsNullOrWhiteSpace(request.Field) ? "<не задано>" : request.Field);
                return Ok(new AskResponse(NoRelevantSourcesAnswer, Array.Empty<DocumentSearchResult>()));
            }

            var context = string.Join(
                "\n\n",
                sources.Select(source => $"[{source.FieldName}/{source.Heading}] {source.Content}"));

            var messages = new List<ChatMessage>
            {
                new(ChatRole.System, SystemPrompt),
                new(ChatRole.User, $"Context:\n{context}\n\nQuestion: {request.Question}")
            };

            try
            {
                var response = await _chat.GetResponseAsync(messages, cancellationToken: cancellationToken);
                return Ok(new AskResponse(response.Text ?? string.Empty, sources));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "RAG-ответ недоступен (чат-модель не сконфигурирована или недоступна)");
                return Problem(
                    title: "Чат-модель недоступна",
                    detail: "Проверьте настройки AI:Chat (endpoint/model/apiKey) и доступность провайдера.",
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        }
    }
}
