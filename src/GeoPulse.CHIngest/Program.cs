using Confluent.Kafka;
using GeoPulse.AI;
using GeoPulse.CHIngest;
using GeoPulse.Infrastructure;
using GeoPulse.Messaging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

var builder = Host.CreateApplicationBuilder(args);

// appsettings.json ищем рядом с dll (AppContext.BaseDirectory), а не по текущей рабочей директории.
builder.Configuration.SetBasePath(AppContext.BaseDirectory);
builder.Configuration.AddJsonFile("appsettings.json", optional: false, reloadOnChange: false);
// Env-переменные добавляем после JSON, чтобы при запуске в контейнере значения из окружения
// (ConnectionStrings__CoreDb, ClickHouse__ConnectionString, Kafka__*) переопределяли appsettings.json.
builder.Configuration.AddEnvironmentVariables();

// OpenTelemetry-трейсинг: PostgreSQL (Npgsql), ClickHouse.Client, исходящий HTTP
// (эмбеддинги, Qdrant gRPC) и Kafka — спаны "GeoPulse.Kafka" продолжают трейс из
// заголовков сообщений (см. KafkaTelemetry).
// Регистрируется ТОЛЬКО при заданном OpenTelemetry:OtlpEndpoint (в compose это
// http://jaeger:4317): без переменной слушателей ActivitySource нет, спаны не
// создаются и traceparent в Kafka не пишется. Если переменная есть, а Jaeger
// остановлен — OTLP-экспортёр молча теряет батчи и не роняет сервис.
var otlpEndpoint = builder.Configuration["OpenTelemetry:OtlpEndpoint"];
if (!string.IsNullOrWhiteSpace(otlpEndpoint))
{
    // Подписка на все источники конвейера одна для всех сервисов: источники,
    // которых в этом процессе нет, просто не срабатывают.
    builder.Services
        .AddOpenTelemetry()
        .ConfigureResource(resource => resource.AddService("GeoPulse.CHIngest"))
        .WithTracing(tracing => tracing
            .AddSource("GeoPulse.WebAPI", "GeoPulse.Kafka", "GeoPulse.AI", "ClickHouse.Client")
            .AddHttpClientInstrumentation()
            .AddNpgsql()
            .AddOtlpExporter(options => options.Endpoint = new Uri(otlpEndpoint)));
}

var bootstrapServers = builder.Configuration["Kafka:BootstrapServers"]
    ?? throw new InvalidOperationException("Не задан Kafka:BootstrapServers в appsettings.json.");

var postgresConnectionString = builder.Configuration.GetConnectionString(DatabaseConfiguration.ConnectionStringName)
    ?? throw new InvalidOperationException("Не задана ConnectionStrings:CoreDb в appsettings.json.");

// Один продюсер на DLQ: публикует некорректные события в production-daily-dlq.
builder.Services.AddSingleton<IProducer<string, string>>(_ =>
    new ProducerBuilder<string, string>(new ProducerConfig { BootstrapServers = bootstrapServers }).Build());
builder.Services.AddSingleton<DlqPublisher>();

// Создание топика при старте: CHIngest может быть запущен до первого прогона ingestion.
builder.Services.AddSingleton<TopicProvisioner>();

// Резолв npdWellBoreCode → well_id: справочник читается из PostgreSQL с кэшем.
builder.Services.AddGeoPulseWellIdResolver(postgresConnectionString);

// AI-абстракции (IEmbeddingGenerator) + Qdrant для индексации описаний SODIR.
builder.Services.AddGeoPulseAI(builder.Configuration);

builder.Services.AddHostedService<CHIngestService>();

// Второй читатель — отдельный топик SODIR: ClickHouse (помесячная добыча) + Qdrant (описания).
builder.Services.AddHostedService<SodirCHIngestWorker>();

using var host = builder.Build();
await host.RunAsync();
