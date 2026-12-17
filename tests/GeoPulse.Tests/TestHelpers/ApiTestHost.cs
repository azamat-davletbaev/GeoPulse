namespace GeoPulse.Tests.TestHelpers;

/// <summary>
/// Лёгкий in-memory хост контроллеров WebAPI (TestServer) с подменой зависимостей.
/// Позволяет проверять реальный HTTP-контракт (статус-коды, JSON-сериализацию, camelCase)
/// без поднятия внешней БД и без изменения продового Program.cs.
/// </summary>
internal static class ApiTestHost
{
    public static async Task<(WebApplication App, HttpClient Client)> StartAsync(Action<IServiceCollection> configureServices)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddControllers()
            .AddApplicationPart(typeof(AnalyticsController).Assembly);
        builder.Services.AddProblemDetails();
        // Та же политика rate limiting, что и в продовом Program.cs (DocumentsController):
        // нужна, чтобы POST /api/documents/ask проходил реальный конвейер ограничения частоты.
        builder.Services.AddRateLimiter(DocumentsController.ConfigureRateLimiter);
        // Настройки чат-модели по умолчанию: контроллеры, которым нужен AiChatOptions
        // (DocumentsController), конструируются без конфигурации в in-memory тестах.
        builder.Services.AddSingleton(new AiChatOptions());
        // Настройки Advanced RAG и pass-through rewriter по умолчанию: DocumentsController
        // конструируется без полной конфигурации, а тесты переписывания регистрируют свои
        // IQueryRewriter/AiRagOptions после этих значений (последняя регистрация побеждает).
        builder.Services.AddSingleton(new AiRagOptions());
        builder.Services.AddSingleton<IQueryRewriter>(new PassthroughQueryRewriter());

        configureServices(builder.Services);

        var app = builder.Build();
        // UseRouting явный, чтобы UseRateLimiter видел метаданные [EnableRateLimiting] эндпоинта.
        app.UseRouting();
        app.UseRateLimiter();
        app.MapControllers();
        await app.StartAsync();

        return (app, app.GetTestClient());
    }
}

/// <summary>
/// Pass-through переписыватель запроса для тестов по умолчанию: возвращает исходный вопрос,
/// чтобы базовые тесты RAG-эндпоинта не зависели от LLM-переписывания.
/// </summary>
internal sealed class PassthroughQueryRewriter : IQueryRewriter
{
    public Task<string> RewriteAsync(
        string question,
        IReadOnlyList<ChatTurn>? history,
        string? field,
        CancellationToken cancellationToken = default) => Task.FromResult(question);
}
