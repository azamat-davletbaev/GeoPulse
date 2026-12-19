using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.AI;

namespace GeoPulse.Tests.Unit;

/// <summary>
/// Маршрутизация 1C-интента в POST /api/documents/ask: для вопросов про склад, остатки,
/// заявки и отказ оборудования векторный поиск Qdrant полностью пропускается (embedding
/// и поиск не вызываются, sources пуст), используется компактный 1C-системный промпт,
/// а в ChatOptions.Tools передаются только сфокусированные 1C-инструменты +
/// get_wells_by_field (иначе локальная qwen3:8b тонет в чанках и схемах и отвечает
/// текстом вместо tool_call), при этом MaxOutputTokens не ниже 2048, чтобы блок
/// &lt;think&gt; не обрезал tool_calls.
/// </summary>
public sealed class DocumentsAskOneCIntentRoutingTests
{
    private const string OneCQuestion =
        "На нагнетательной скважине Volve 15/9-F-5 отказал насос ППД-001 — проверь остаток в 1С " +
        "и оформи непроведённую заявку.";

    private const string DocumentQuestion = "Какие породы вскрыты?";

    [Theory]
    [InlineData(OneCQuestion)]
    [InlineData("Проверь остатки на складе по месторождению Volve")]
    [InlineData("Оформи заявку на закупку клапана")]
    [InlineData("Скважина встала: вышел из строя насос")]
    [InlineData("Насос сломан, есть ли ППД на складе 1c?")]
    [InlineData("Проверь поломку оборудования")]
    public void IsOneCIntent_DetectsOneCQuestions(string question) =>
        Assert.True(DocumentsController.IsOneCIntent(question));

    [Theory]
    [InlineData(DocumentQuestion)]
    [InlineData("Сколько скважин на месторождении Volve?")]
    [InlineData("Привет! Что ты умеешь?")]
    [InlineData("")]
    [InlineData(null)]
    public void IsOneCIntent_IgnoresOtherQuestions(string? question) =>
        Assert.False(DocumentsController.IsOneCIntent(question));

    [Fact]
    public async Task Ask_WithOneCIntent_SkipsQdrantAndSendsFocusedOneCTools()
    {
        var search = new RecordingSearchService(BuildSources(5));
        var chat = new CapturingChatClient();

        var (app, client) = await ApiTestHost.StartAsync(services =>
        {
            services.AddSingleton(new AiChatOptions { DisableThinking = true });
            services.AddSingleton<IDocumentSearchService>(search);
            services.AddSingleton<IChatClient>(chat);
            RegisterTools(services);
        });

        try
        {
            var response = await client.PostAsJsonAsync(
                "/api/documents/ask",
                new { question = OneCQuestion, field = (string?)null });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var body = await response.Content.ReadFromJsonAsync<AskResponse>();
            Assert.NotNull(body);
            // 1C-интент: embedding + Qdrant не вызываются, sources пуст, нерелевантные
            // документные чанки не попадают ни в промпт, ни в UI-карточки источников.
            Assert.Equal(0, search.Calls);
            Assert.Equal(0, search.LastTopK);
            Assert.Empty(body.Sources);

            Assert.NotNull(chat.LastOptions);
            var toolNames = Assert.IsAssignableFrom<IList<AITool>>(chat.LastOptions!.Tools)
                .OfType<AIFunction>()
                .Select(function => function.Name)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToList();
            Assert.Equal(
                new[]
                {
                    "create_1c_issue_request",
                    "create_1c_purchase_request",
                    "get_1c_maintenance_orders",
                    "get_1c_warehouse_stock",
                    "get_wells_by_field"
                },
                toolNames);
            Assert.True(
                chat.LastOptions.MaxOutputTokens >= 2048,
                $"MaxOutputTokens должен быть не ниже 2048, фактически {chat.LastOptions.MaxOutputTokens}.");
            // qwen3:8b: <think> отключён (reasoning_effort = none) только для 1C-интента.
            Assert.Equal(ReasoningEffort.None, chat.LastOptions.Reasoning?.Effort);

            var sent = Assert.IsAssignableFrom<IReadOnlyList<ChatMessage>>(chat.LastMessages);
            var system = Assert.Single(sent, message => message.Role == ChatRole.System).Text;
            // Компактный 1C-промпт вместо полного GroundedSystemPrompt: qwen3:8b с контекстом
            // 4096 токенов иначе обрезается на <think> и не успевает сформировать tool_calls.
            Assert.Contains("1C:Enterprise warehouse / equipment request task", system);
            Assert.Contains("create_1c_purchase_request", system);
            Assert.Contains("create_1c_issue_request", system);
            Assert.Contains("COMPLETE THE WORKFLOW IN THE SAME TURN", system);
            Assert.Contains("in the same turn", system);
            // Цепочка «остаток → черновик» должна доводиться до tool_call в том же ходе,
            // а итоговый ответ обязан содержать номер черновика, код, количество и статус.
            Assert.Contains("ЗК-000001", system);
            Assert.Contains("000000018", system);
            Assert.Contains("equipment code", system);
            Assert.Contains("quantity", system);
            Assert.Contains("Черновик", system);
            Assert.Contains("[1С]", system);
            Assert.Contains("strictly in Russian", system);
            Assert.True(system.Length < 2000, $"1C-промпт должен быть компактным, длина {system.Length}.");
            Assert.DoesNotContain("DO NOT reply with a one-line refusal", system);
            Assert.DoesNotContain("petroleum engineering knowledge", system);

            var user = sent.Last(message => message.Role == ChatRole.User).Text;
            Assert.Contains(OneCQuestion, user);
            // Ни одного чанка Qdrant (и блока Context) в промпт 1C-интента не попадает.
            Assert.DoesNotContain("Context:", user);
            Assert.DoesNotContain("VOLVE/Heading", user);
        }
        finally
        {
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task Ask_WithoutOneCIntent_KeepsDefaultCoreToolsAndFullContext()
    {
        var search = new RecordingSearchService(BuildSources(5));
        var chat = new CapturingChatClient();

        var (app, client) = await ApiTestHost.StartAsync(services =>
        {
            services.AddSingleton(new AiChatOptions { DisableThinking = true });
            services.AddSingleton<IDocumentSearchService>(search);
            services.AddSingleton<IChatClient>(chat);
            RegisterTools(services);
        });

        try
        {
            var response = await client.PostAsJsonAsync(
                "/api/documents/ask",
                new { question = DocumentQuestion, field = (string?)null });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            Assert.Equal(5, search.LastTopK);

            Assert.NotNull(chat.LastOptions);
            var tools = Assert.IsAssignableFrom<IList<AITool>>(chat.LastOptions!.Tools);
            var toolNames = tools
                .OfType<AIFunction>()
                .Select(function => function.Name)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToList();
            Assert.Equal(
                new[]
                {
                    "get_production_forecast",
                    "get_production_metrics",
                    "get_well_trajectory_summary",
                    "get_wells_by_field",
                    "list_volve_wells"
                },
                toolNames);
            Assert.InRange(tools.Count, 1, 6);
            Assert.True(chat.LastOptions.MaxOutputTokens >= 2048);
            // Вне 1C-интента размышления модели не отключаются.
            Assert.Null(chat.LastOptions.Reasoning);

            var sent = Assert.IsAssignableFrom<IReadOnlyList<ChatMessage>>(chat.LastMessages);
            var system = Assert.Single(sent, message => message.Role == ChatRole.System).Text;
            Assert.Contains("Prefer the facts from the Context", system);
            Assert.DoesNotContain("1C:Enterprise warehouse / equipment request task", system);

            var user = sent.Last(message => message.Role == ChatRole.User).Text;
            // Без 1C-интента чанки не обрезаются и передаются все пять.
            Assert.Contains(new string('x', 3000), user);
            Assert.Contains("VOLVE/Heading4", user);
        }
        finally
        {
            await app.DisposeAsync();
        }
    }

    private static IReadOnlyList<DocumentSearchResult> BuildSources(int count) =>
        Enumerable.Range(0, count)
            .Select(index => new DocumentSearchResult(
                "field_description",
                "VOLVE",
                null,
                $"Heading{index}",
                new string('x', 3000),
                $"40:Heading{index}:0",
                0.90 - (index * 0.05)))
            .ToList();

    private static void RegisterTools(IServiceCollection services)
    {
        foreach (var name in GeopulseToolSet.ToolNames)
        {
            AIFunction tool = AIFunctionFactory.Create(() => "ok", name);
            services.AddSingleton(tool);
        }
    }

    /// <summary>Стаб поиска: отдаёт первые topK чанков и запоминает запрошенный topK.</summary>
    private sealed class RecordingSearchService : IDocumentSearchService
    {
        private readonly IReadOnlyList<DocumentSearchResult> _results;

        public RecordingSearchService(IReadOnlyList<DocumentSearchResult> results) => _results = results;

        public int LastTopK { get; private set; }

        public int Calls { get; private set; }

        public Task<IReadOnlyList<DocumentSearchResult>> SearchAsync(
            string query,
            int topK = 5,
            string? fieldName = null,
            float? scoreThreshold = 0.48f,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            LastTopK = topK;
            return Task.FromResult<IReadOnlyList<DocumentSearchResult>>(
                _results.Take(Math.Max(0, topK)).ToList());
        }
    }

    /// <summary>Чат-клиент-заглушка: запоминает ChatOptions и отправленные сообщения.</summary>
    private sealed class CapturingChatClient : IChatClient
    {
        public ChatOptions? LastOptions { get; private set; }

        public IReadOnlyList<ChatMessage>? LastMessages { get; private set; }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            LastOptions = options;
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
            throw new NotSupportedException("Стриминг в RAG-эндпоинте не используется.");

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
