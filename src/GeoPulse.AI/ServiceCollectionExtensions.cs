using System.ClientModel;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenAI;
using Qdrant.Client;

namespace GeoPulse.AI
{
    /// <summary>
    /// Регистрация AI-абстракций (Microsoft.Extensions.AI) и векторного хранилища Qdrant.
    /// Чат и эмбеддинги настраиваются через OpenAI-совместимые endpoint'ы из конфигурации,
    /// поэтому локально работает Ollama, а в проде — DeepSeek + любой embedding-провайдер.
    /// </summary>
    public static class ServiceCollectionExtensions
    {
        /// <summary>Подключает IChatClient, IEmbeddingGenerator, QdrantClient и сервисы RAG.</summary>
        public static IServiceCollection AddGeoPulseAI(this IServiceCollection services, IConfiguration configuration)
        {
            var chat = configuration.GetSection("AI:Chat").Get<AiChatOptions>() ?? new AiChatOptions();
            var embedding = configuration.GetSection("AI:Embedding").Get<AiEmbeddingOptions>() ?? new AiEmbeddingOptions();
            var search = configuration.GetSection("AI:Search").Get<AiSearchOptions>() ?? new AiSearchOptions();
            var rag = configuration.GetSection("AI:Rag").Get<AiRagOptions>() ?? new AiRagOptions();
            var qdrant = configuration.GetSection("Qdrant").Get<QdrantOptions>() ?? new QdrantOptions();

            services.AddSingleton(chat);
            services.AddSingleton(embedding);
            services.AddSingleton(search);
            services.AddSingleton(rag);
            services.AddSingleton(qdrant);

            // Advanced RAG: условное переписывание запроса (LLM) и ONNX cross-encoder реранкер.
            // Оба безопасно деградируют: rewriter возвращает исходный вопрос при сбое/таймауте,
            // реранкер при отсутствии model.onnx/vocab.txt отключается (IsAvailable=false).
            services.AddSingleton<IQueryRewriter, LlmQueryRewriter>();
            services.AddSingleton<IReranker, OnnxCrossEncoderReranker>();

            services.AddSingleton(_ => new QdrantClient(qdrant.Host, qdrant.Port, qdrant.UseHttps));

            // Ленивая регистрация: клиент создаётся при первом разрешении, поэтому сервисы,
            // которым нужен только embedding (CHIngest), никогда не трогают чат-модель.
            services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(_ =>
            {
                var client = CreateOpenAiClient(embedding.Endpoint, embedding.ApiKey);
                return client.GetEmbeddingClient(embedding.Model).AsIEmbeddingGenerator();
            });

            // UseFunctionInvocation: модель может вызывать зарегистрированные функции-инструменты
            // (дата-инструменты GeoPulse и 1C) и получать их результаты в рамках одного запроса.
            // Максимум 3 итерации tool-call защищает от зацикливания и контролирует расход токенов.
            // IncludeDetailedErrors: при ошибке инструмента (например, 1C недоступна) модель получает
            // текст нашего curated-исключения, а не общее «Error: Function failed.».
            services.AddSingleton<IChatClient>(_ =>
            {
                var client = CreateOpenAiClient(chat.Endpoint, chat.ApiKey);
                return client.GetChatClient(chat.Model).AsIChatClient()
                    .AsBuilder()
                    .UseFunctionInvocation(configure: functionClient =>
                    {
                        functionClient.MaximumIterationsPerRequest = 3;
                        functionClient.IncludeDetailedErrors = true;
                    })
                    .Build();
            });

            services.AddSingleton<QdrantCollectionInitializer>();
            services.AddSingleton<DocumentIndexer>();
            services.AddSingleton<DocumentSearchService>();
            // Интерфейсная регистрация (тот же singleton) — точка подмены поиска
            // в тестах RAG-эндпоинта и при замене векторного хранилища.
            services.AddSingleton<IDocumentSearchService>(sp => sp.GetRequiredService<DocumentSearchService>());

            return services;
        }

        private static OpenAIClient CreateOpenAiClient(string endpoint, string apiKey)
        {
            var options = new OpenAIClientOptions { Endpoint = new Uri(endpoint) };
            var credential = new ApiKeyCredential(string.IsNullOrWhiteSpace(apiKey) ? "not-needed" : apiKey);
            return new OpenAIClient(credential, options);
        }
    }
}
