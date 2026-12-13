using GeoPulse.Sodir.Ingestion;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);

// appsettings.json ищем рядом с dll (AppContext.BaseDirectory), как в остальных сервисах.
builder.Configuration.SetBasePath(AppContext.BaseDirectory);
builder.Configuration.AddJsonFile("appsettings.json", optional: false, reloadOnChange: false);
// Env-переменные переопределяют JSON (Kafka__BootstrapServers, Sodir__*).
builder.Configuration.AddEnvironmentVariables();

builder.Services.AddScoped<SodirIngestionService>();

using var host = builder.Build();
using var scope = host.Services.CreateScope();
var ingestionService = scope.ServiceProvider.GetRequiredService<SodirIngestionService>();
await ingestionService.RunAsync();
