using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.AI;

namespace GeoPulse.Tests.Unit;

/// <summary>
/// Маршрутизация инструментов по интенту и доступность MCP-инструментов при пустой выдаче
/// Qdrant: аналитические/каталожные/отчётные вопросы должны получать 5–6 релевантных схем
/// вместо всех 14, а чистое приветствие — не получать схем вовсе.
/// </summary>
public sealed class DocumentsAskToolRoutingTests
{
    public static TheoryData<string, string[]> RoutingCases => new()
    {
        {
            "How many fields are in the North Sea?",
            new[]
            {
                "get_licence_info",
                "get_production_metrics",
                "get_sodir_fields_summary",
                "get_sodir_licences_summary",
                "get_wellbore_info",
                "get_wells_by_field"
            }
        },
        {
            "Which licences are active?",
            new[]
            {
                "get_licence_info",
                "get_production_metrics",
                "get_sodir_fields_summary",
                "get_sodir_licences_summary",
                "get_wellbore_info",
                "get_wells_by_field"
            }
        },
        {
            "Export an Excel report for Volve",
            new[]
            {
                "generate_production_report",
                "get_production_forecast",
                "get_production_metrics",
                "get_wells_by_field",
                "list_volve_wells"
            }
        },
        {
            "Build a forecast for Volve",
            new[]
            {
                "generate_production_report",
                "get_production_forecast",
                "get_production_metrics",
                "get_wells_by_field",
                "list_volve_wells"
            }
        },
        {
            "На нагнетательной скважине Volve отказал насос ППД-001 — проверь остаток в 1С",
            new[]
            {
                "create_1c_issue_request",
                "create_1c_purchase_request",
                "get_1c_maintenance_orders",
                "get_1c_warehouse_stock",
                "get_wells_by_field"
            }
        },
        {
            "Какой дебит у скважины 15/9-F-14?",
            new[]
            {
                "get_production_forecast",
                "get_production_metrics",
                "get_well_trajectory_summary",
                "get_wells_by_field",
                "list_volve_wells"
            }
        }
    };

    [Theory]
    [MemberData(nameof(RoutingCases))]
    public async Task Ask_WithEmptySearch_PassesRelevantToolsAndAtMostSix(
        string question,
        string[] expectedToolNames)
    {
        var chat = new CapturingChatClient();

        var (app, client) = await ApiTestHost.StartAsync(services =>
        {
            services.AddSingleton<IDocumentSearchService>(new EmptySearchService());
            services.AddSingleton<IChatClient>(chat);
            RegisterTools(services);
        });

        try
        {
            var response = await client.PostAsJsonAsync(
                "/api/documents/ask",
                new { question, field = (string?)null });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<AskResponse>();
            Assert.NotNull(body);
            Assert.Empty(body.Sources);

            Assert.NotNull(chat.LastOptions);
            var tools = Assert.IsAssignableFrom<IList<AITool>>(chat.LastOptions!.Tools);
            var names = tools
                .OfType<AIFunction>()
                .Select(function => function.Name)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToList();
            Assert.Equal(expectedToolNames, names);
            Assert.InRange(tools.Count, 1, 6);

            var system = Assert.Single(
                Assert.IsAssignableFrom<IReadOnlyList<ChatMessage>>(chat.LastMessages),
                message => message.Role == ChatRole.System).Text;
            if (expectedToolNames.Contains("create_1c_issue_request", StringComparer.Ordinal))
            {
                Assert.Contains("1C:Enterprise warehouse / equipment request task", system);
            }
            else
            {
                Assert.Contains("GeoPulse AI assistant", system);
                Assert.Contains("no matching documents were found", system);
            }
        }
        finally
        {
            await app.DisposeAsync();
        }
    }

    [Theory]
    [InlineData("Привет!")]
    [InlineData("Hello!")]
    [InlineData("Спасибо!")]
    public async Task Ask_WithEmptySearchAndPureGreeting_PassesNoTools(string question)
    {
        var chat = new CapturingChatClient();

        var (app, client) = await ApiTestHost.StartAsync(services =>
        {
            services.AddSingleton<IDocumentSearchService>(new EmptySearchService());
            services.AddSingleton<IChatClient>(chat);
            RegisterTools(services);
        });

        try
        {
            var response = await client.PostAsJsonAsync(
                "/api/documents/ask",
                new { question, field = (string?)null });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.NotNull(chat.LastOptions);
            var tools = Assert.IsAssignableFrom<IList<AITool>>(chat.LastOptions!.Tools);
            Assert.Empty(tools);
            Assert.Equal(1, chat.Invocations);
        }
        finally
        {
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task Ask_WithEmptySearchAndMetaQuestion_StillPassesTools()
    {
        var chat = new CapturingChatClient();

        var (app, client) = await ApiTestHost.StartAsync(services =>
        {
            services.AddSingleton<IDocumentSearchService>(new EmptySearchService());
            services.AddSingleton<IChatClient>(chat);
            RegisterTools(services);
        });

        try
        {
            var response = await client.PostAsJsonAsync(
                "/api/documents/ask",
                new { question = "Привет! Что ты умеешь и по каким данным отвечаешь?", field = (string?)null });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var tools = Assert.IsAssignableFrom<IList<AITool>>(chat.LastOptions!.Tools);
            Assert.NotEmpty(tools);
            Assert.InRange(tools.Count, 1, 6);
        }
        finally
        {
            await app.DisposeAsync();
        }
    }

    [Theory]
    [InlineData("How many fields are in the North Sea?", DocumentsController.AskIntent.CatalogAndMap)]
    [InlineData("Which licences are active?", DocumentsController.AskIntent.CatalogAndMap)]
    [InlineData("Export an Excel report for Volve", DocumentsController.AskIntent.ReportAndForecast)]
    [InlineData("Build a forecast for Volve", DocumentsController.AskIntent.ReportAndForecast)]
    [InlineData("Проверь остатки на складе 1С", DocumentsController.AskIntent.OneC)]
    [InlineData("Какие породы вскрыты?", DocumentsController.AskIntent.Default)]
    [InlineData("Какой дебит у скважины 15/9-F-14?", DocumentsController.AskIntent.Default)]
    public void ResolveIntent_RoutesByKeyword(string question, DocumentsController.AskIntent expected) =>
        Assert.Equal(expected, DocumentsController.ResolveIntent(question));

    [Theory]
    [InlineData("Привет!", true)]
    [InlineData("Hello", true)]
    [InlineData("Спасибо!", true)]
    [InlineData("Привет! Что ты умеешь?", false)]
    [InlineData("Привет, сколько полей на севере?", false)]
    [InlineData("", false)]
    public void IsPureGreeting_OnlyMatchesGreetingsWithoutContent(string question, bool expected) =>
        Assert.Equal(expected, DocumentsController.IsPureGreeting(question));

    [Fact]
    public async Task Ask_ExtractsActionMarkersIntoStructuredActionsAndStripsThemFromAnswer()
    {
        var chat = new CapturingChatClient(
            "Отчёт готов.\n" +
            "[[action:download|/api/Reports/monthly.xlsx|Скачать Excel (.xlsx)]]\n" +
            "[[action:map|Volve|Показать на карте]]\n" +
            "[[action:forecast|3|Открыть прогноз]]");

        var (app, client) = await ApiTestHost.StartAsync(services =>
        {
            services.AddSingleton<IDocumentSearchService>(new EmptySearchService());
            services.AddSingleton<IChatClient>(chat);
            RegisterTools(services);
        });

        try
        {
            var response = await client.PostAsJsonAsync(
                "/api/documents/ask",
                new { question = "Export an Excel report for Volve", field = (string?)null });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<AskResponse>();
            Assert.NotNull(body);
            Assert.Equal("Отчёт готов.", body.Answer);
            Assert.NotNull(body.Actions);
            Assert.Equal(3, body.Actions!.Count);
            Assert.Equal(
                new ChatAction("download", "Скачать Excel (.xlsx)", "/api/Reports/monthly.xlsx"),
                body.Actions[0]);
            Assert.Equal(
                new ChatAction("map", "Показать на карте", null, "Volve"),
                body.Actions[1]);
            Assert.Equal(
                new ChatAction("forecast", "Открыть прогноз", null, "3"),
                body.Actions[2]);
        }
        finally
        {
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task Ask_ExtractsPlainReportUrlIntoDownloadAction()
    {
        var chat = new CapturingChatClient("Готово: /api/Reports/monthly.csv");

        var (app, client) = await ApiTestHost.StartAsync(services =>
        {
            services.AddSingleton<IDocumentSearchService>(new EmptySearchService());
            services.AddSingleton<IChatClient>(chat);
            RegisterTools(services);
        });

        try
        {
            var response = await client.PostAsJsonAsync(
                "/api/documents/ask",
                new { question = "Export a CSV report for Volve", field = (string?)null });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<AskResponse>();
            Assert.NotNull(body);
            var action = Assert.Single(body.Actions!);
            Assert.Equal("download", action.Type);
            Assert.Equal("Скачать CSV (.csv)", action.Label);
            Assert.Equal("/api/Reports/monthly.csv", action.Url);
        }
        finally
        {
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task Ask_CapturesReportDownloadActionFromInvokedToolResult()
    {
        var reports = new GeopulseReportTools();
        var method = typeof(GeopulseReportTools)
            .GetMethod(nameof(GeopulseReportTools.GenerateProductionReportAsync))!;
        AIFunction reportTool = AIFunctionFactory.Create(
            method,
            reports,
            "generate_production_report",
            "Generate a ready-to-download production report link.");
        var fakeChat = new ToolCallingChatClient();
        var chat = new FunctionInvokingChatClient(fakeChat);

        var (app, client) = await ApiTestHost.StartAsync(services =>
        {
            services.AddSingleton<IDocumentSearchService>(new EmptySearchService());
            services.AddSingleton<IChatClient>(chat);
            services.AddSingleton(reportTool);
        });

        try
        {
            var response = await client.PostAsJsonAsync(
                "/api/documents/ask",
                new { question = "Export an Excel report for Volve", field = (string?)null });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<AskResponse>();
            Assert.NotNull(body);
            Assert.Equal("Отчёт готов.", body.Answer);
            var action = Assert.Single(body.Actions!);
            Assert.Equal("download", action.Type);
            Assert.Equal("Скачать Excel (.xlsx)", action.Label);
            Assert.Equal("/api/Reports/monthly.xlsx", action.Url);
        }
        finally
        {
            await app.DisposeAsync();
        }
    }

    private static void RegisterTools(IServiceCollection services)
    {
        foreach (var name in GeopulseToolSet.ToolNames)
        {
            AIFunction tool = AIFunctionFactory.Create(() => "ok", name);
            services.AddSingleton(tool);
        }
    }

    private sealed class EmptySearchService : IDocumentSearchService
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
        private readonly string _reply;

        public CapturingChatClient(string reply = "ok") => _reply = reply;

        public ChatOptions? LastOptions { get; private set; }

        public IReadOnlyList<ChatMessage>? LastMessages { get; private set; }

        public int Invocations { get; private set; }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Invocations++;
            LastOptions = options;
            LastMessages = messages as IReadOnlyList<ChatMessage> ?? messages.ToList();
            return Task.FromResult(new ChatResponse(new List<ChatMessage>
            {
                new(ChatRole.Assistant, _reply)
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

    /// <summary>
    /// Чат-заглушка для FunctionInvokingChatClient: на первом вызове просит инструмент
    /// generate_production_report, на втором возвращает финальный текст.
    /// </summary>
    private sealed class ToolCallingChatClient : IChatClient
    {
        private int _calls;

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            _calls++;
            if (_calls == 1)
            {
                var call = new FunctionCallContent(
                    "call-1",
                    "generate_production_report",
                    new Dictionary<string, object?>
                    {
                        ["scope"] = "field",
                        ["format"] = "xlsx"
                    });
                return Task.FromResult(new ChatResponse(new List<ChatMessage>
                {
                    new(ChatRole.Assistant, new List<AIContent> { call })
                }));
            }

            return Task.FromResult(new ChatResponse(new List<ChatMessage>
            {
                new(ChatRole.Assistant, "Отчёт готов.")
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
