using Confluent.Kafka;
using GeoPulse.Consumer;
using GeoPulse.Infrastructure;
using GeoPulse.Messaging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);

// appsettings.json ищем рядом с dll (AppContext.BaseDirectory), а не по текущей рабочей директории.
builder.Configuration.SetBasePath(AppContext.BaseDirectory);
builder.Configuration.AddJsonFile("appsettings.json", optional: false, reloadOnChange: false);
// Env-переменные добавляем после JSON, чтобы при запуске в контейнере значения из окружения
// (ConnectionStrings__CoreDb, Kafka__*) переопределяли appsettings.json.
builder.Configuration.AddEnvironmentVariables();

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
