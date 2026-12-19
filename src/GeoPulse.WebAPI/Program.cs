using System.Reflection;
using GeoPulse.AI;
using GeoPulse.AI.Telemetry;
using GeoPulse.Infrastructure;
using GeoPulse.Mcp;
using GeoPulse.Mcp.Ports;
using GeoPulse.WebAPI.Analytics;
using GeoPulse.WebAPI.Controllers;
using GeoPulse.WebAPI.Forecast;
using GeoPulse.WebAPI.Health;
using GeoPulse.WebAPI.Mcp;
using GeoPulse.WebAPI.Observability;
using GeoPulse.WebAPI.Reports;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.FileProviders;
using Npgsql;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Prometheus;

var builder = WebApplication.CreateBuilder(args);

// prometheus-net: отключаем встроенный auto-адаптер .NET Meters (он публикует все метры с
// префиксом Meter — geopulse_ai_... — и тянет посторонние инструменты в /metrics) и
// публикуем AiTelemetry через собственный точный мост Meter("GeoPulse.AI") с нужными именами.
Prometheus.Metrics.SuppressDefaultMetrics(new SuppressDefaultMetricOptions { SuppressMeters = true });
var meterBridge = new GeoPulseMeterBridge(Prometheus.Metrics.DefaultFactory, AiTelemetry.SourceName);
builder.Services.AddSingleton(meterBridge);
AiTelemetry.EnsureInitialized();

builder.Services.AddControllers();
builder.Services.AddProblemDetails();

// Ограничение частоты запросов к RAG-эндпоинту POST /api/documents/ask: фиксированное
// окно 15 запросов/мин на клиентский IP (политика конфигурируется в DocumentsController),
// защищает платный DeepSeek API от внешнего абьюза. Возвращает HTTP 429.
builder.Services.AddRateLimiter(DocumentsController.ConfigureRateLimiter);

// За Caddy (reverse_proxy) реальный IP клиента приходит в X-Forwarded-For; без этого
// rate limiter видел бы один IP контейнера Caddy для всех внешних запросов. WebAPI наружу
// не публикуется (порт смотрит только Caddy), поэтому доверяем заголовку от compose-сети.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    // Подключаем XML-комментарии контроллера (summary) как описания в Swagger.
    var xmlFile = $"{Assembly.GetExecutingAssembly().GetName().Name}.xml";
    var xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFile);
    if (File.Exists(xmlPath))
    {
        options.IncludeXmlComments(xmlPath);
    }
});

// Единая регистрация CoreDbContext и репозиториев (AddGeoPulseInfrastructure), как в Consumer.
// Имя строки подключения общее для всех сервисов — DatabaseConfiguration.ConnectionStringName.
var connectionString = builder.Configuration.GetConnectionString(DatabaseConfiguration.ConnectionStringName)
    ?? DatabaseConfiguration.DefaultConnectionString;

builder.Services.AddGeoPulseInfrastructure(connectionString);

// AI-абстракции (IChatClient, IEmbeddingGenerator) и Qdrant для RAG-поиска по описаниям.
builder.Services.AddGeoPulseAI(builder.Configuration);

// Аналитика читается из ClickHouse; контроллер и отчёты работают через интерфейс-порт.
// CachedMonthlyProductionReader поверх реального сервиса: кэш (30 с) + защита от cache stampede
// + SemaphoreSlim(2,2) на число одновременных SQL-запросов к ClickHouse (снятие Code 241).
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<ClickHouseAnalyticsService>();
builder.Services.AddSingleton<IMonthlyProductionReader>(sp =>
    new CachedMonthlyProductionReader(
        sp.GetRequiredService<ClickHouseAnalyticsService>(),
        sp.GetRequiredService<IMemoryCache>()));

// Отчёты: загрузка данных и два независимых генератора форматов.
builder.Services.AddScoped<ReportDataLoader>();
builder.Services.AddSingleton<XlsxReportWriter>();
builder.Services.AddSingleton<CsvReportWriter>();

// /health проверяет PostgreSQL через пробу, а не через DbContext напрямую.
builder.Services.AddScoped<IDatabaseHealthProbe, DatabaseHealthProbe>();

// ML-прогноз: две ONNX-модели (нефть + обводнённость) и метрики валидации из Models/.
// InferenceSession живёт внутри singleton-обёртки OnnxForecastModel; при отсутствии файлов
// моделей IsAvailable=false и /api/forecast вернёт 503, не роняя приложение.
// Модели регистрируются как keyed-сервисы ("oil"/"watercut") и инжектятся в ForecastService.
builder.Services.AddKeyedSingleton<IForecastModel>("oil", (services, _) =>
    new OnnxForecastModel(
        Path.Combine(AppContext.BaseDirectory, "Models", "oil_forecast.onnx"),
        services.GetRequiredService<ILogger<OnnxForecastModel>>()));
builder.Services.AddKeyedSingleton<IForecastModel>("watercut", (services, _) =>
    new OnnxForecastModel(
        Path.Combine(AppContext.BaseDirectory, "Models", "watercut_forecast.onnx"),
        services.GetRequiredService<ILogger<OnnxForecastModel>>()));
builder.Services.AddSingleton(ForecastMetricsLoader.Load(
    Path.Combine(AppContext.BaseDirectory, "Models", "forecast_metrics.json")));
// Scoped, а не singleton: ForecastService зависит от scoped IWellRepository (EF Core DbContext).
builder.Services.AddScoped<ForecastService>();

// MCP: in-process сервер /mcp для внешних MCP-клиентов (Claude Desktop, Cursor, Cline) и
// инструменты GeoPulse/1C. Адаптеры портов — singleton (scoped-зависимости резолвятся внутри
// через scope), поэтому инструменты тоже singleton. Без отдельного контейнера.
builder.Services.AddSingleton<ISodirProductionReader, SodirProductionReader>();
builder.Services.AddSingleton<ISodirWellboreReader, SodirWellboreReader>();
builder.Services.AddSingleton<ISodirLicenceReader, SodirLicenceReader>();
builder.Services.AddSingleton<ISodirCatalogReader, SodirCatalogReader>();
builder.Services.AddSingleton<IProductionMetricsService, ProductionMetricsService>();
builder.Services.AddSingleton<IProductionForecastService, ProductionForecastService>();
builder.Services.AddGeoPulseMcp(builder.Configuration);

// OpenTelemetry-трейсинг (и в Debug, и в Release): входящие запросы (AspNetCore),
// исходящие HTTP (1C, эмбеддинги, чат), PostgreSQL (Npgsql, стабильные спаны вместо
// beta-инструментации EF Core), ClickHouse.Client, RAG/MCP ("GeoPulse.AI") и Kafka
// ("GeoPulse.Kafka").
// Регистрируется ТОЛЬКО при заданном OpenTelemetry:OtlpEndpoint: в compose это
// http://jaeger:4317, Jaeger поднимается по требованию профилем observability.
//   * переменной нет (локальный запуск без Jaeger) — трейсинг не подключается вовсе:
//     слушателей ActivitySource нет, спаны не создаются, памяти не расходуют;
//   * переменная есть, а Jaeger остановлен — OTLP-экспортёр молча теряет батчи
//     (ошибки экспорта не роняют сервис), поэтому always-on контейнер Jaeger не нужен.
var otlpEndpoint = builder.Configuration["OpenTelemetry:OtlpEndpoint"];
if (!string.IsNullOrWhiteSpace(otlpEndpoint))
{
    builder.Services
        .AddOpenTelemetry()
        .ConfigureResource(resource => resource.AddService("GeoPulse.WebAPI"))
        .WithTracing(tracing => tracing
            .AddSource("GeoPulse.WebAPI", "GeoPulse.Kafka", "GeoPulse.AI", "ClickHouse.Client")
            .AddAspNetCoreInstrumentation(options =>
            {
                // Health-check (docker, каждые 10 с) и scrape Prometheus не трассируем:
                // иначе они забивают хранилище Jaeger фоновым шумом.
                options.Filter = context =>
                    !context.Request.Path.StartsWithSegments("/health") &&
                    !context.Request.Path.StartsWithSegments("/metrics");
            })
            .AddHttpClientInstrumentation()
            .AddNpgsql()
            .AddOtlpExporter(options => options.Endpoint = new Uri(otlpEndpoint)));
}

var app = builder.Build();

// UseForwardedHeaders первым: за Caddy (reverse_proxy) реальный IP клиента приходит в
// X-Forwarded-For, и он должен быть восстановлен до rate limiter и метрик.
app.UseForwardedHeaders();

// Необработанные исключения отдаются клиенту как application/problem+json (RFC 7807).
// Это самый внешний middleware: он должен стоять выше всего, что может бросить исключение.
app.UseExceptionHandler();

// Метрики Prometheus (prometheus-net): HTTP-метрики + метрики рантайма/процесса.
// Стоит как можно раньше, чтобы в счётчики попадали ВСЕ запросы, включая 404 и
// будущие 401 (аутентификации в приложении пока нет). Наружу /metrics закрыт в Caddyfile.
app.UseHttpMetrics();

// Явный UseRouting ОБЯЗАТЕЛЕН: если его не вызвать, WebApplication сам оборачивает
// конвейер (UseRouting вставляется в начало), и тогда метрики считались бы уже
// ПОСЛЕ сопоставления маршрута. С явным вызовом порядок фиксирован:
// исключения -> метрики -> маршрутизация -> endpoints.
app.UseRouting();

// Rate limiting (политика "documents-ask" на POST /api/documents/ask) — после UseRouting,
// чтобы были доступны метаданные [EnableRateLimiting] эндпоинта.
app.UseRateLimiter();

// MCP Streamable HTTP endpoint — ЯВНО /mcp (в SDK 2.4.1 дефолтный pattern у MapMcp —
// пустая строка ""). Мапится до статики/фолбэков, чтобы POST /mcp отвечал JSON-RPC/SSE, а не 404.
app.MapMcp("/mcp");

// Swagger доступен во всех окружениях: это демо-стенд, а контракт смок-теста
// (tests/smoke/webapi-smoke.ps1) проверяет GET /swagger/v1/swagger.json на 200,
// в том числе при развёртывании на сервере (ASPNETCORE_ENVIRONMENT=Production).
app.UseSwagger();
app.UseSwaggerUI();

// Статический фронт (папка web/) — раздаётся самим WebAPI.
// Локально путь разрешается относительно корня содержимого (корень репозитория),
// в опубликованном/контейнерном образе — рядом с исполняемым файлом.
var webRoot = Path.Combine(app.Environment.ContentRootPath, "web");
if (!Directory.Exists(webRoot))
{
    webRoot = Path.Combine(AppContext.BaseDirectory, "web");
}

if (Directory.Exists(webRoot))
{
    var webFileProvider = new PhysicalFileProvider(webRoot);
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = webFileProvider });
    app.UseStaticFiles(new StaticFileOptions { FileProvider = webFileProvider });
}

// GET /metrics — exposition-формат Prometheus (метрики процесса .NET и HTTP).
// Регистрируется ПОСЛЕ UseRouting: это обычный endpoint (exposition-сервер
// prometheus-net), путь по умолчанию совпадает со scrape_configs в
// observability/prometheus/prometheus.yml.
app.MapMetrics();

app.MapControllers();

app.Run();
