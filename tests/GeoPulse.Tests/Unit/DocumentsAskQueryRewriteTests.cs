using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.AI;

namespace GeoPulse.Tests.Unit;

/// <summary>
/// Проверяет гейтинг условного переписывания запроса в POST /api/documents/ask: rewrite
/// срабатывает только при <c>EnableQueryRewrite=true</c>, вне 1C-интента и при наличии истории
/// диалога или выбранного месторождения (Field). Переписанный запрос уходит в поиск (Qdrant),
/// а итоговый вопрос модели остаётся исходным.
/// </summary>
public sealed class DocumentsAskQueryRewriteTests
{
    private const string RewrittenQuery = "REWRITTEN_EN_QUERY_15_9_F_12";

    [Fact]
    public async Task Ask_WithHistory_RewritesSearchQueryButKeepsOriginalQuestionForAnswer()
    {
        var search = new RecordingSearchService();
        var chat = new CapturingChatClient();
        var rewriter = new RecordingQueryRewriter(RewrittenQuery);

        var (app, client) = await ApiTestHost.StartAsync(services =>
        {
            services.AddSingleton<IDocumentSearchService>(search);
            services.AddSingleton<IChatClient>(chat);
            services.AddSingleton<IQueryRewriter>(rewriter);
        });

        try
        {
            var response = await client.PostAsJsonAsync(
                "/api/documents/ask",
                new
                {
                    question = "А какие породы вскрыты?",
                    field = (string?)null,
                    history = new[]
                    {
                        new { role = "user", text = "Расскажи о скважине 15/9-F-12" },
                        new { role = "assistant", text = "Это добывающая скважина Volve." }
                    }
                });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            Assert.Equal(1, rewriter.Calls);
            Assert.Equal("А какие породы вскрыты?", rewriter.LastQuestion);
            Assert.Null(rewriter.LastField);
            Assert.Equal(2, rewriter.LastHistory?.Count);

            // Поиск получает переписанный запрос...
            Assert.Equal(RewrittenQuery, search.LastQuery);

            // ...а итоговый ответ модели — исходный вопрос пользователя.
            var sent = Assert.IsAssignableFrom<IReadOnlyList<ChatMessage>>(chat.LastMessages);
            var user = sent.Last(message => message.Role == ChatRole.User).Text;
            Assert.Contains("А какие породы вскрыты?", user);
            Assert.DoesNotContain(RewrittenQuery, user);
        }
        finally
        {
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task Ask_WithFieldButNoHistory_TriggersRewrite()
    {
        var search = new RecordingSearchService();
        var rewriter = new RecordingQueryRewriter(RewrittenQuery);

        var (app, client) = await ApiTestHost.StartAsync(services =>
        {
            services.AddSingleton<IDocumentSearchService>(search);
            services.AddSingleton<IChatClient>(new CapturingChatClient());
            services.AddSingleton<IQueryRewriter>(rewriter);
        });

        try
        {
            var response = await client.PostAsJsonAsync(
                "/api/documents/ask",
                new { question = "Какие породы вскрыты?", field = "VOLVE" });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(1, rewriter.Calls);
            Assert.Equal("VOLVE", rewriter.LastField);
            Assert.Equal(RewrittenQuery, search.LastQuery);
        }
        finally
        {
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task Ask_SingleTurnWithoutField_DoesNotRewrite()
    {
        var search = new RecordingSearchService();
        var rewriter = new RecordingQueryRewriter(RewrittenQuery);

        var (app, client) = await ApiTestHost.StartAsync(services =>
        {
            services.AddSingleton<IDocumentSearchService>(search);
            services.AddSingleton<IChatClient>(new CapturingChatClient());
            services.AddSingleton<IQueryRewriter>(rewriter);
        });

        try
        {
            const string question = "Какие породы вскрыты?";
            var response = await client.PostAsJsonAsync(
                "/api/documents/ask",
                new { question, field = (string?)null });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(0, rewriter.Calls);
            Assert.Equal(question, search.LastQuery);
        }
        finally
        {
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task Ask_OneCIntent_DoesNotRewriteAndSkipsSearchEvenWithFieldAndHistory()
    {
        var search = new RecordingSearchService();
        var rewriter = new RecordingQueryRewriter(RewrittenQuery);

        var (app, client) = await ApiTestHost.StartAsync(services =>
        {
            services.AddSingleton<IDocumentSearchService>(search);
            services.AddSingleton<IChatClient>(new CapturingChatClient());
            services.AddSingleton<IQueryRewriter>(rewriter);
        });

        try
        {
            const string question = "Проверь остатки на складе по месторождению Volve";
            var response = await client.PostAsJsonAsync(
                "/api/documents/ask",
                new
                {
                    question,
                    field = "VOLVE",
                    history = new[] { new { role = "user", text = "Привет" } }
                });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(0, rewriter.Calls);
            // 1C-интент не обращается к Qdrant: поиск не выполняется вовсе.
            Assert.Equal(0, search.Calls);
            Assert.Null(search.LastQuery);
        }
        finally
        {
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task Ask_WhenRewriteDisabled_DoesNotRewrite()
    {
        var search = new RecordingSearchService();
        var rewriter = new RecordingQueryRewriter(RewrittenQuery);

        var (app, client) = await ApiTestHost.StartAsync(services =>
        {
            services.AddSingleton(new AiRagOptions { EnableQueryRewrite = false });
            services.AddSingleton<IDocumentSearchService>(search);
            services.AddSingleton<IChatClient>(new CapturingChatClient());
            services.AddSingleton<IQueryRewriter>(rewriter);
        });

        try
        {
            const string question = "Какие породы вскрыты?";
            var response = await client.PostAsJsonAsync(
                "/api/documents/ask",
                new { question, field = "VOLVE" });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(0, rewriter.Calls);
            Assert.Equal(question, search.LastQuery);
        }
        finally
        {
            await app.DisposeAsync();
        }
    }

    private sealed class RecordingSearchService : IDocumentSearchService
    {
        public string? LastQuery { get; private set; }

        public int Calls { get; private set; }

        public Task<IReadOnlyList<DocumentSearchResult>> SearchAsync(
            string query,
            int topK = 5,
            string? fieldName = null,
            float? scoreThreshold = 0.48f,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            LastQuery = query;
            return Task.FromResult<IReadOnlyList<DocumentSearchResult>>(Array.Empty<DocumentSearchResult>());
        }
    }

    private sealed class RecordingQueryRewriter : IQueryRewriter
    {
        private readonly string _rewritten;

        public RecordingQueryRewriter(string rewritten) => _rewritten = rewritten;

        public int Calls { get; private set; }

        public string? LastQuestion { get; private set; }

        public string? LastField { get; private set; }

        public IReadOnlyList<ChatTurn>? LastHistory { get; private set; }

        public Task<string> RewriteAsync(
            string question,
            IReadOnlyList<ChatTurn>? history,
            string? field,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            LastQuestion = question;
            LastField = field;
            LastHistory = history;
            return Task.FromResult(_rewritten);
        }
    }

    private sealed class CapturingChatClient : IChatClient
    {
        public IReadOnlyList<ChatMessage>? LastMessages { get; private set; }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            LastMessages = messages as IReadOnlyList<ChatMessage> ?? messages.ToList();
            return Task.FromResult(new ChatResponse(new List<ChatMessage>
            {
                new(ChatRole.Assistant, "ok")
            }));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Стриминг не используется.");

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
