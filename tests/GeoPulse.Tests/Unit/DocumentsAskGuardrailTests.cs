using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.AI;

namespace GeoPulse.Tests.Unit;

/// <summary>
/// Два режима заземления RAG-эндпоинта POST /api/documents/ask: при непустой выдаче Qdrant
/// (режим A) промпт приоритетно опирается на контекст, но при неполном покрытии (конкретная
/// скважина против отчётов уровня месторождения) требует гибкого ответа с пометкой пробела,
/// а не однострочного отказа; при пустой выдаче (режим B) чат-модель всё равно вызывается с
/// fallback-промптом общего помощника, который не выдумывает конкретные факты и явно сообщает
/// об отсутствии документов в базе знаний.
/// </summary>
public sealed class DocumentsAskGuardrailTests
{
    [Fact]
    public async Task Ask_WhenSearchReturnsEmpty_CallsChatClientWithFallbackPrompt()
    {
        var search = new StubDocumentSearchService(Array.Empty<DocumentSearchResult>());
        var chat = new CountingChatClient(
            "Привет! Я ассистент GeoPulse. Могу ответить на общие вопросы по нефтегазовой тематике. " +
            "В базе знаний GeoPulse не найдено подходящих документов по этому запросу.");

        var (app, client) = await ApiTestHost.StartAsync(services =>
        {
            services.AddSingleton<IDocumentSearchService>(search);
            services.AddSingleton<IChatClient>(chat);
        });

        try
        {
            const string question = "Привет! Что ты умеешь и по каким данным отвечаешь?";
            var response = await client.PostAsJsonAsync(
                "/api/documents/ask",
                new { question, field = (string?)null });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var body = await response.Content.ReadFromJsonAsync<AskResponse>();
            Assert.NotNull(body);
            Assert.Contains("GeoPulse", body.Answer);
            Assert.Empty(body.Sources);

            Assert.Equal(1, search.Calls);
            Assert.Equal(1, chat.Invocations);

            var sent = Assert.IsAssignableFrom<IReadOnlyList<ChatMessage>>(chat.LastMessages);
            var system = Assert.Single(sent, message => message.Role == ChatRole.System).Text;
            Assert.Contains("GeoPulse AI assistant", system);
            Assert.Contains("Volve", system);
            Assert.Contains("SODIR", system);
            Assert.Contains("strictly in Russian", system);
            Assert.Contains("simple math", system);
            Assert.Contains("general conversational questions", system);
            Assert.Contains("general professional knowledge", system);
            Assert.Contains("Never invent specific metrics", system);
            Assert.Contains("no matching documents were found", system);
            Assert.Contains("В базе знаний GeoPulse не найдено подходящих документов по этому запросу", system);
            Assert.DoesNotContain("Prefer the facts from the Context", system);
            Assert.DoesNotContain("one-line refusal", system);

            var user = sent.Last(message => message.Role == ChatRole.User).Text;
            Assert.Contains(question, user);
            Assert.DoesNotContain("Context:", user);
        }
        finally
        {
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task Ask_WhenSourcesFound_UsesHybridGroundedPromptAndReturnsAnswer()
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
            var system = Assert.Single(sent, message => message.Role == ChatRole.System).Text;
            Assert.Contains("Prefer the facts from the Context", system);
            Assert.Contains("[Field/Heading]", system);
            Assert.Contains("dates", system);
            Assert.Contains("company names", system);
            Assert.Contains("strictly in Russian", system);
            Assert.Contains("DO NOT reply with a one-line refusal", system);
            Assert.Contains("specific report details for that exact item were not found", system);
            Assert.Contains("general petroleum engineering knowledge", system);
            Assert.Contains("do not fabricate specific well numbers", system);
            Assert.DoesNotContain("В предоставленных материалах этой информации нет", system);
            Assert.DoesNotContain("no matching documents were found", system);

            var user = sent.Last(message => message.Role == ChatRole.User).Text;
            Assert.Contains("Context:", user);
            Assert.Contains("TROLL/Reservoir", user);
        }
        finally
        {
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task Ask_WhenContextCoversOnlyFieldLevelReports_StillCallsChatWithHybridPrompt()
    {
        var source = new DocumentSearchResult(
            "field_report",
            "VOLVE",
            null,
            "Discovery_report",
            "The Volve field was discovered in 1993 and developed with subsea wells.",
            "VOLVE:Discovery_report:0",
            0.62);
        var chat = new CountingChatClient(
            "Конкретных данных по скважине 15/9-F-12 в документах не найдено. " +
            "По месторождению Volve известно, что оно разрабатывалось субморскими скважинами [VOLVE/Discovery_report].");

        var (app, client) = await ApiTestHost.StartAsync(services =>
        {
            services.AddSingleton<IDocumentSearchService>(new StubDocumentSearchService(new[] { source }));
            services.AddSingleton<IChatClient>(chat);
        });

        try
        {
            const string question = "Что известно о скважине 15/9-F-12?";
            var response = await client.PostAsJsonAsync(
                "/api/documents/ask",
                new { question, field = (string?)null });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var body = await response.Content.ReadFromJsonAsync<AskResponse>();
            Assert.NotNull(body);
            Assert.Single(body.Sources);
            Assert.Equal(1, chat.Invocations);

            var sent = Assert.IsAssignableFrom<IReadOnlyList<ChatMessage>>(chat.LastMessages);
            var system = Assert.Single(sent, message => message.Role == ChatRole.System).Text;
            // Гибридный режим: не однострочный отказ, а пометка пробела + ответ по полю.
            Assert.Contains("15/9-F-12", system);
            Assert.Contains("Discovery_report", system);
            Assert.Contains("DO NOT reply with a one-line refusal", system);
            Assert.Contains("general petroleum engineering knowledge", system);
            Assert.DoesNotContain("В предоставленных материалах этой информации нет", system);

            var user = sent.Last(message => message.Role == ChatRole.User).Text;
            Assert.Contains("Context:", user);
            Assert.Contains("VOLVE/Discovery_report", user);
            Assert.Contains(question, user);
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
            float? scoreThreshold = 0.48f,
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
