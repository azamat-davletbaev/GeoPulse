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
        private readonly DocumentSearchService _search;
        private readonly IChatClient _chat;
        private readonly ILogger<DocumentsController> _logger;

        /// <summary>Конструктор.</summary>
        public DocumentsController(
            DocumentSearchService search,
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
            var context = string.Join(
                "\n\n",
                sources.Select(source => $"[{source.FieldName}/{source.Heading}] {source.Content}"));

            var messages = new List<ChatMessage>
            {
                new(ChatRole.System,
                    "Ты — помощник по нефтегазовым месторождениям. Отвечай кратко и по-русски, " +
                    "опираясь ТОЛЬКО на предоставленный контекст. Если ответа в контексте нет — так и скажи."),
                new(ChatRole.User, $"Контекст:\n{context}\n\nВопрос: {request.Question}")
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
