using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.AI;

namespace GeoPulse.Tests.Unit;

/// <summary>
/// Защита RAG-эндпоинта POST /api/documents/ask от галлюцинаций: при пустой выдаче Qdrant
/// (ни одного чанка выше порога релевантности) чат-модель не вызывается вовсе, а клиент
/// получает детерминированный отказ; при непустой выдаче промпт запрещает внешние знания.
/// </summary>
public sealed class DocumentsAskGuardrailTests
{
    /// <summary>Ожидаемый детерминированный ответ при пустой выдаче поиска.</summary>
    private const string NoRelevantSourcesAnswer =
        "По вашему запросу в базе документов не найдено релевантных материалов (ниже порога релевантности). " +
        "Попробуйте переформулировать запрос на английском языке или уточнить месторождение.";

    [Fact]
    public async Task Ask_WhenSearchReturnsEmpty_DoesNotCallChatClient_AndReturnsFallback()
    {
        var search = new StubDocumentSearchService(Array.Empty<DocumentSearchResult>());
        var chat = new CountingChatClient();

        var (app, client) = await ApiTestHost.StartAsync(services =>
        {
            services.AddSingleton<IDocumentSearchService>(search);
            services.AddSingleton<IChatClient>(chat);
        });

        try
        {
            var response = await client.PostAsJsonAsync(
                "/api/documents/ask",
                new { question = "Какие инциденты и аварии были на месторождении TROLL в 2023 году?", field = (string?)null });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var body = await response.Content.ReadFromJsonAsync<AskResponse>();
            Assert.NotNull(body);
            Assert.Equal(NoRelevantSourcesAnswer, body.Answer);
            Assert.Empty(body.Sources);

            Assert.Equal(1, search.Calls);
            Assert.Equal(0, chat.Invocations);
        }
        finally
        {
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task Ask_WhenSourcesFound_LocksPromptToContextAndReturnsAnswer()
    {
        var source = new DocumentSearchResult(
            "field_description",
            "TROLL",
            null,
            "Reservoir",
            "Upper Jurassic sandstones.",
            "43437:Reservoir:0",
            0.81);
        var chat = new CountingChatClient("Верхнеюрские песчаники [TROLL/Reservoir].");

        var (app, client) = await ApiTestHost.StartAsync(services =>
        {
            services.AddSingleton<IDocumentSearchService>(new StubDocumentSearchService(new[] { source }));
            services.AddSingleton<IChatClient>(chat);
        });

        try
        {
            var response = await client.PostAsJsonAsync(
                "/api/documents/ask",
                new { question = "Какие породы вскрыты?", field = "TROLL" });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var body = await response.Content.ReadFromJsonAsync<AskResponse>();
            Assert.NotNull(body);
            Assert.Equal("Верхнеюрские песчаники [TROLL/Reservoir].", body.Answer);
            Assert.Single(body.Sources);
            Assert.Equal(1, chat.Invocations);

            var sent = Assert.IsAssignableFrom<IReadOnlyList<ChatMessage>>(chat.LastMessages);
            var system = Assert.Single(sent, message => message.Role == ChatRole.System);
            Assert.Contains("ONLY the facts", system.Text);
            Assert.Contains("Outside knowledge", system.Text);
            Assert.Contains("dates", system.Text);
            Assert.Contains("company names", system.Text);
            Assert.Contains("strictly in Russian", system.Text);
            Assert.Contains("В предоставленных материалах этой информации нет", system.Text);

            var user = sent.Last(message => message.Role == ChatRole.User).Text;
            Assert.Contains("Context:", user);
            Assert.Contains("TROLL/Reservoir", user);
        }
        finally
        {
            await app.DisposeAsync();
        }
    }

    /// <summary>Стаб поиска: фиксированная выдача и счётчик обращений к Qdrant-слою.</summary>
    private sealed class StubDocumentSearchService : IDocumentSearchService
    {
        private readonly IReadOnlyList<DocumentSearchResult> _results;

        public StubDocumentSearchService(IReadOnlyList<DocumentSearchResult> results) => _results = results;

        public int Calls { get; private set; }

        public Task<IReadOnlyList<DocumentSearchResult>> SearchAsync(
            string query,
            int topK = 5,
            string? fieldName = null,
            float? scoreThreshold = 0.55f,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(_results);
        }
    }

    /// <summary>Чат-клиент-заглушка: считает вызовы и запоминает отправленные сообщения.</summary>
    private sealed class CountingChatClient : IChatClient
    {
        private readonly string _reply;

        public CountingChatClient(string reply = "stub answer") => _reply = reply;

        public int Invocations { get; private set; }

        public IReadOnlyList<ChatMessage>? LastMessages { get; private set; }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Invocations++;
            LastMessages = messages as IReadOnlyList<ChatMessage> ?? messages.ToList();
            return Task.FromResult(new ChatResponse
            {
                Messages = new List<ChatMessage> { new(ChatRole.Assistant, _reply) }
            });
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Invocations++;
            throw new NotSupportedException("Стриминг в RAG-эндпоинте не используется.");
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
