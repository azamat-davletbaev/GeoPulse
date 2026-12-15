using GeoPulse.Ingestion.Service;
using GeoPulse.Ingestion.Service.Reports;
using GeoPulse.Ingestion.Service.Sodir;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);

// appsettings.json ищем рядом с dll (AppContext.BaseDirectory), а не по текущей рабочей директории,
// чтобы путь к Excel и настройки Kafka не зависели от места запуска процесса.
builder.Configuration.SetBasePath(AppContext.BaseDirectory);
builder.Configuration.AddJsonFile("appsettings.json", optional: false, reloadOnChange: false);
// Env-переменные добавляем после JSON, чтобы при запуске в контейнере значения из окружения
// (Kafka__BootstrapServers, Kafka__SodirTopic, INGESTION_SOURCE) переопределяли appsettings.json.
builder.Configuration.AddEnvironmentVariables();

builder.Services.AddScoped<IngestionService>();
builder.Services.AddScoped<SodirIngestionService>();
builder.Services.AddScoped<ReportsIngestionService>();

// Источник импорта: --source volve|sodir|all (по умолчанию volve) или INGESTION_SOURCE.
var source = IngestionSourceSelector.Resolve(args, builder.Configuration);

using var host = builder.Build();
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
