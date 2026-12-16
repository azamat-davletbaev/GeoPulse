using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.AI;

namespace GeoPulse.Tests.Unit;

/// <summary>
/// Проверки интеграции function-invocation: IChatClient обёрнут в FunctionInvokingChatClient
/// с лимитом итераций 3, а DocumentsController.Ask передаёт зарегистрированные инструменты
/// в ChatOptions.Tools.
/// </summary>
public sealed class DocumentsAskFunctionInvocationTests
{
    private sealed class StubSearch : IDocumentSearchService
    {
        public Task<IReadOnlyList<DocumentSearchResult>> SearchAsync(
            string query,
            int topK = 5,
            string? fieldName = null,
            float? scoreThreshold = 0.48f,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DocumentSearchResult>>(Array.Empty<DocumentSearchResult>());
    }

    private sealed class CapturingChatClient : IChatClient
    {
        public ChatOptions? LastOptions { get; private set; }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            LastOptions = options;
            return Task.FromResult(new ChatResponse(new List<ChatMessage>
            {
                new(ChatRole.Assistant, "ok")
            }));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    [Fact]
    public void AddGeoPulseAI_ConfiguresFunctionInvocationWithIterationCap()
    {
        var services = new ServiceCollection();
        services.AddGeoPulseAI(new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        var chat = provider.GetRequiredService<IChatClient>();

        var functionClient = Assert.IsType<FunctionInvokingChatClient>(chat);
        Assert.Equal(3, functionClient.MaximumIterationsPerRequest);
    }

    [Fact]
    public async Task Ask_PassesRegisteredToolsToChatClient()
    {
        var search = new StubSearch();
        var chat = new CapturingChatClient();
        AIFunction tool = AIFunctionFactory.Create(() => "ok", "get_wells_by_field");

        var (app, client) = await ApiTestHost.StartAsync(services =>
        {
            services.AddSingleton<IDocumentSearchService>(search);
            services.AddSingleton<IChatClient>(chat);
            services.AddSingleton(tool);
        });

        try
        {
            var response = await client.PostAsJsonAsync(
                "/api/documents/ask",
                new { question = "Сколько скважин на месторождении Volve?", field = (string?)null });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.NotNull(chat.LastOptions);
            var tools = Assert.IsAssignableFrom<IList<AITool>>(chat.LastOptions!.Tools);
            var passed = Assert.IsAssignableFrom<AIFunction>(Assert.Single(tools));
            Assert.Equal("get_wells_by_field", passed.Name);
        }
        finally
        {
            await app.DisposeAsync();
        }
    }
}
