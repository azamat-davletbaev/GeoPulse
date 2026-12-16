using Confluent.Kafka;
using GeoPulse.Consumer;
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
// (ConnectionStrings__CoreDb, Kafka__*) переопределяли appsettings.json.
builder.Configuration.AddEnvironmentVariables();

// OpenTelemetry-трейсинг: PostgreSQL (Npgsql), исходящий HTTP и Kafka — спаны
// "GeoPulse.Kafka" продолжают трейс из заголовков сообщений (см. KafkaTelemetry).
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
        .ConfigureResource(resource => resource.AddService("GeoPulse.Consumer"))
        .WithTracing(tracing => tracing
            .AddSource("GeoPulse.WebAPI", "GeoPulse.Kafka", "GeoPulse.AI", "ClickHouse.Client")
            .AddHttpClientInstrumentation()
            .AddNpgsql()
            .AddOtlpExporter(options => options.Endpoint = new Uri(otlpEndpoint)));
}

var connectionString = builder.Configuration.GetConnectionString(DatabaseConfiguration.ConnectionStringName)
    ?? DatabaseConfiguration.DefaultConnectionString;

builder.Services.AddGeoPulseInfrastructure(connectionString);

var bootstrapServers = builder.Configuration["Kafka:BootstrapServers"]
    ?? throw new InvalidOperationException("Не задан Kafka:BootstrapServers в appsettings.json.");

// Один продюсер на DLQ: публикует оригинальные сообщения в production-daily-dlq.
builder.Services.AddSingleton<IProducer<string, string>>(_ =>
    new ProducerBuilder<string, string>(new ProducerConfig { BootstrapServers = bootstrapServers }).Build());

// Общая публикация в DLQ (формат заголовков reason/source-topic одинаков для всех консьюмеров).
builder.Services.AddSingleton<DlqPublisher>();

// Создание топика при старте: иначе подписка падает, пока ingestion не опубликует первое событие.
builder.Services.AddSingleton<TopicProvisioner>();

builder.Services.AddHostedService<ProductionConsumerService>();

// Второй читатель — отдельный топик SODIR в том же процессе (без нового контейнера).
builder.Services.AddHostedService<SodirConsumerWorker>();

using var host = builder.Build();
await host.RunAsync();
