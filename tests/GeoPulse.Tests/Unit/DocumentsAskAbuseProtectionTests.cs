using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.AI;

namespace GeoPulse.Tests.Unit;

/// <summary>
/// Защита публичного RAG-эндпоинта POST /api/documents/ask от абьюза: вопрос длиннее
/// <see cref="DocumentsController.MaxQuestionLength"/> отклоняется с HTTP 400 до вызова
/// поиска/LLM, а превышение частоты запросов (фиксированное окно 15/мин на IP) возвращает
/// HTTP 429 от встроенного rate limiter ASP.NET Core.
/// </summary>
public sealed class DocumentsAskAbuseProtectionTests
{
    [Fact]
    public async Task Ask_WithOversizedQuestion_ReturnsBadRequest()
    {
        var search = new StubDocumentSearchService();
        var chat = new CountingChatClient();

        var (app, client) = await ApiTestHost.StartAsync(services =>
        {
            services.AddSingleton<IDocumentSearchService>(search);
            services.AddSingleton<IChatClient>(chat);
        });

        try
        {
            var question = new string('x', DocumentsController.MaxQuestionLength + 1);
            var response = await client.PostAsJsonAsync(
                "/api/documents/ask",
                new { question, field = (string?)null });

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(0, search.Calls);
            Assert.Equal(0, chat.Invocations);
        }
        finally
        {
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task Ask_ExceedingRateLimit_ReturnsTooManyRequests()
    {
        var search = new StubDocumentSearchService();
        var chat = new CountingChatClient();

        var (app, client) = await ApiTestHost.StartAsync(services =>
        {
            services.AddSingleton<IDocumentSearchService>(search);
            services.AddSingleton<IChatClient>(chat);
        });

        try
        {
            const string question = "Какие породы вскрыты?";
            // Предел политики — 15 запросов в окне; первые 15 проходят, 16-й отбивается 429.
            const int allowedPerWindow = 15;
            for (var attempt = 0; attempt < allowedPerWindow; attempt++)
            {
                var allowed = await client.PostAsJsonAsync(
                    "/api/documents/ask",
                    new { question, field = (string?)null });
                Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
            }

            var chatInvocationsBefore = chat.Invocations;

            var limited = await client.PostAsJsonAsync(
                "/api/documents/ask",
                new { question, field = (string?)null });

            Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
            // Отклонённый запрос не доходит до LLM: счётчик вызовов чата не изменился.
            Assert.Equal(chatInvocationsBefore, chat.Invocations);
        }
        finally
        {
            await app.DisposeAsync();
        }
    }

    private sealed class StubDocumentSearchService : IDocumentSearchService
    {
        public int Calls { get; private set; }

        public Task<IReadOnlyList<DocumentSearchResult>> SearchAsync(
            string query,
            int topK = 5,
            string? fieldName = null,
            float? scoreThreshold = 0.48f,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult<IReadOnlyList<DocumentSearchResult>>(Array.Empty<DocumentSearchResult>());
        }
    }

    private sealed class CountingChatClient : IChatClient
    {
        public int Invocations { get; private set; }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Invocations++;
            return Task.FromResult(new ChatResponse(new List<ChatMessage>
            {
                new(ChatRole.Assistant, "ok")
            }));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Стриминг в RAG-эндпоинте не используется.");

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
