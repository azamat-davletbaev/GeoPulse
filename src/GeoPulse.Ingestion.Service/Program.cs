using GeoPulse.Ingestion.Service;
using GeoPulse.Ingestion.Service.Reports;
using GeoPulse.Ingestion.Service.Sodir;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

var builder = Host.CreateApplicationBuilder(args);

// appsettings.json ищем рядом с dll (AppContext.BaseDirectory), а не по текущей рабочей директории,
// чтобы путь к Excel и настройки Kafka не зависели от места запуска процесса.
builder.Configuration.SetBasePath(AppContext.BaseDirectory);
builder.Configuration.AddJsonFile("appsettings.json", optional: false, reloadOnChange: false);
// Env-переменные добавляем после JSON, чтобы при запуске в контейнере значения из окружения
// (Kafka__BootstrapServers, Kafka__SodirTopic, INGESTION_SOURCE) переопределяли appsettings.json.
builder.Configuration.AddEnvironmentVariables();

// OpenTelemetry-трейсинг публикации в Kafka ("GeoPulse.Kafka", контекст уходит в заголовки
// сообщений — см. KafkaTelemetry) и исходящего HTTP (эмбеддинги). PostgreSQL-инструментация
// не подключается: импортёр в БД не пишет.
// Регистрируется ТОЛЬКО при заданном OpenTelemetry:OtlpEndpoint (в compose это
// http://jaeger:4317): без переменной слушателей ActivitySource нет, спаны не
// создаются и traceparent в Kafka не пишется. Если переменная есть, а Jaeger
// остановлен — OTLP-экспортёр молча теряет батчи и не роняет сервис.
var otlpEndpoint = builder.Configuration["OpenTelemetry:OtlpEndpoint"];
if (!string.IsNullOrWhiteSpace(otlpEndpoint))
{
    builder.Services
        .AddOpenTelemetry()
        .ConfigureResource(resource => resource.AddService("GeoPulse.Ingestion.Service"))
        .WithTracing(tracing => tracing
            .AddSource("GeoPulse.WebAPI", "GeoPulse.Kafka", "GeoPulse.AI", "ClickHouse.Client")
            .AddHttpClientInstrumentation()
            .AddOtlpExporter(options => options.Endpoint = new Uri(otlpEndpoint)));
}

builder.Services.AddScoped<IngestionService>();
builder.Services.AddScoped<SodirIngestionService>();
builder.Services.AddScoped<ReportsIngestionService>();

// Источник импорта: --source volve|sodir|all (по умолчанию volve) или INGESTION_SOURCE.
var source = IngestionSourceSelector.Resolve(args, builder.Configuration);

using var host = builder.Build();

// Провайдер трейсинга создаёт TelemetryHostedService при старте хоста, но импортёр —
// одноразовый запуск без host.RunAsync(): резолвим TracerProvider явно, чтобы слушатели
// ActivitySource и OTLP-экспортёр существовали до первой публикации события.
// При остановке процесса (dispose хоста) провайдер сбрасывает накопленные батчи спанов.
if (!string.IsNullOrWhiteSpace(otlpEndpoint))
{
    host.Services.GetRequiredService<TracerProvider>();
}

using var scope = host.Services.CreateScope();

// Volve — Excel + WITSML-траектории → production-daily; SODIR — CSV → sodir-ingest.
// Для all контуры идут последовательно: сначала Volve (ключевой датасет), затем SODIR.
if (source is IngestionSource.Volve or IngestionSource.All)
{
    await scope.ServiceProvider.GetRequiredService<IngestionService>().RunAsync();
}

if (source is IngestionSource.Sodir or IngestionSource.All)
{
    await scope.ServiceProvider.GetRequiredService<SodirIngestionService>().RunAsync();
}

// Отчёты Volve: нарезка повествовательных PDF/TXT на чанки report.document → sodir-ingest → Qdrant.
if (source is IngestionSource.Reports)
{
    await scope.ServiceProvider.GetRequiredService<ReportsIngestionService>().RunAsync();
}
