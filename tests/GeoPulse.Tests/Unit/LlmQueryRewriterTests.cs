using Microsoft.Extensions.AI;

namespace GeoPulse.Tests.Unit;

/// <summary>
/// Проверяет условное переписывание запроса: очистку блока &lt;think&gt;/кавычек, передачу
/// истории и месторождения в промпт, сохранение требования о кодах скважин/лицензий,
/// ограничение истории последними 4 ходами и fallback на исходный вопрос при сбое/пустом ответе.
/// </summary>
public sealed class LlmQueryRewriterTests
{
    private const string OriginalQuestion = "А какие породы вскрыты?";

    [Fact]
    public async Task RewriteAsync_StripsThinkBlockAndNormalizesReply()
    {
        var chat = new StubChatClient("<think>reasoning about the well</think>  \"Volve 15/9-F-12 reservoir\" ");
        var rewriter = Create(chat);

        var result = await rewriter.RewriteAsync(OriginalQuestion, null, "VOLVE");

        Assert.Equal("Volve 15/9-F-12 reservoir", result);
        Assert.Equal(1, chat.Invocations);
    }

    [Fact]
    public async Task RewriteAsync_SendsHistoryFieldAndCodePreservationRule()
    {
        var chat = new StubChatClient("reservoir of well 15/9-F-12");
        var rewriter = Create(chat);
        var history = new List<ChatTurn>
        {
            new("user", "Расскажи о скважине 15/9-F-12"),
            new("assistant", "Это добывающая скважина Volve.")
        };

        await rewriter.RewriteAsync(OriginalQuestion, history, "VOLVE");

        var sent = Assert.IsAssignableFrom<IReadOnlyList<ChatMessage>>(chat.LastMessages);
        var system = Assert.Single(sent, message => message.Role == ChatRole.System).Text;
        Assert.Contains("Preserve ALL wellbore codes", system);
        Assert.Contains("15/9-F-12", system);
        Assert.Contains("1174 S", system);
        Assert.Contains("English search query", system);

        var user = sent.Last(message => message.Role == ChatRole.User).Text;
        Assert.Contains("Field context: VOLVE", user);
        Assert.Contains("User: Расскажи о скважине 15/9-F-12", user);
        Assert.Contains("Assistant: Это добывающая скважина Volve.", user);
        Assert.Contains($"Follow-up question: {OriginalQuestion}", user);

        Assert.NotNull(chat.LastOptions);
        Assert.Equal(128, chat.LastOptions!.MaxOutputTokens);
        Assert.Null(chat.LastOptions.Tools);
    }

    [Fact]
    public async Task RewriteAsync_KeepsOnlyLastFourHistoryTurns()
    {
        var chat = new StubChatClient("rewritten query");
        var rewriter = Create(chat);
        var history = Enumerable.Range(0, 6)
            .Select(index => new ChatTurn("user", $"turn-{index}"))
            .ToList();

        await rewriter.RewriteAsync(OriginalQuestion, history, null);

        var sent = Assert.IsAssignableFrom<IReadOnlyList<ChatMessage>>(chat.LastMessages);
        var user = sent.Last(message => message.Role == ChatRole.User).Text;
        Assert.DoesNotContain("turn-0", user);
        Assert.DoesNotContain("turn-1", user);
        Assert.Contains("turn-2", user);
        Assert.Contains("turn-5", user);
    }

    [Fact]
    public async Task RewriteAsync_WhenChatThrows_FallsBackToOriginalQuestion()
    {
        var chat = new StubChatClient("unused") { ThrowOnCall = true };
        var rewriter = Create(chat);

        var result = await rewriter.RewriteAsync(OriginalQuestion, null, "VOLVE");

        Assert.Equal(OriginalQuestion, result);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("<think>answer was truncated before finishing")]
    public async Task RewriteAsync_WhenReplyUnusable_FallsBackToOriginalQuestion(string reply)
    {
        var chat = new StubChatClient(reply);
        var rewriter = Create(chat);

        var result = await rewriter.RewriteAsync(OriginalQuestion, null, "VOLVE");

        Assert.Equal(OriginalQuestion, result);
    }

    private static LlmQueryRewriter Create(StubChatClient chat) =>
        new(chat, new AiRagOptions(), NullLogger<LlmQueryRewriter>.Instance);

    private sealed class StubChatClient : IChatClient
    {
        private readonly string _reply;

        public StubChatClient(string reply) => _reply = reply;

        public int Invocations { get; private set; }

        public IReadOnlyList<ChatMessage>? LastMessages { get; private set; }

        public ChatOptions? LastOptions { get; private set; }

        public bool ThrowOnCall { get; init; }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Invocations++;
            LastMessages = messages as IReadOnlyList<ChatMessage> ?? messages.ToList();
            LastOptions = options;
            if (ThrowOnCall)
            {
                throw new InvalidOperationException("LLM недоступна.");
            }

            return Task.FromResult(new ChatResponse(new List<ChatMessage>
            {
                new(ChatRole.Assistant, _reply)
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
