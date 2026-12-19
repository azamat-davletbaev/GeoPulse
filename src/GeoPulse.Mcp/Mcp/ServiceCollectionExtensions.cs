using GeoPulse.Mcp.Mcp;
using GeoPulse.Mcp.OneC;
using GeoPulse.Mcp.Options;
using GeoPulse.Mcp.Tools;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;

namespace GeoPulse.Mcp
{
    /// <summary>Регистрация MCP-инструментов, 1C-интеграции и HTTP/SSE MCP-сервера.</summary>
    public static class ServiceCollectionExtensions
    {
        /// <summary>Секция конфигурации 1C:Enterprise.</summary>
        public const string OneCSectionName = "OneC";

        /// <summary>
        /// Подключает MCP-инструменты GeoPulse и 1C, а также HTTP/SSE MCP-сервер (<c>MapMcp()</c>
        /// в Program.cs). Инструменты регистрируются как singleton, но scoped-репозитории
        /// резолвятся через <see cref="IServiceScopeFactory"/> внутри вызова.
        /// </summary>
        public static IServiceCollection AddGeoPulseMcp(
            this IServiceCollection services,
            IConfiguration configuration)
        {
            ArgumentNullException.ThrowIfNull(services);
            ArgumentNullException.ThrowIfNull(configuration);

            var oneC = configuration.GetSection(OneCSectionName).Get<OneCOptions>() ?? new OneCOptions();
            services.AddSingleton(oneC);

            if (oneC.IsConfigured)
            {
                services.AddHttpClient(OneCClient.HttpClientName, client => client.Timeout = oneC.EffectiveTimeout);
                services.AddSingleton<IOneCClient, OneCClient>();
            }
            else
            {
                // OneC:BaseUrl пуст — встроенный demo/mock-провайдер, реальные вызовы не уходят.
                services.AddSingleton<IOneCClient, MockOneCClient>();
            }

            services.AddSingleton<GeopulseWellTools>();
            services.AddSingleton<GeopulseProductionTools>();
            services.AddSingleton<GeopulseForecastTools>();
            services.AddSingleton<GeopulseObjectTools>();
            services.AddSingleton<GeopulseCatalogTools>();
            services.AddSingleton<GeopulseReportTools>();
            services.AddSingleton<OneCTools>();
            services.AddSingleton<GeopulseToolSet>();

            // Регистрируем каждый AIFunction и McpServerTool через DI-фабрики (ленивое разрешение):
            // McpServerOptionsSetup сам собирает IEnumerable<McpServerTool>, а DocumentsController —
            // IEnumerable<AIFunction> для function-invocation.
            for (var index = 0; index < GeopulseToolSet.ToolCount; index++)
            {
                var slot = index;
                services.AddSingleton<AIFunction>(sp => sp.GetRequiredService<GeopulseToolSet>().Functions[slot]);
                services.AddSingleton<McpServerTool>(sp => sp.GetRequiredService<GeopulseToolSet>().Tools[slot]);
            }

            services.AddMcpServer()
                .WithHttpTransport(_ => { });

            return services;
        }
    }
}
