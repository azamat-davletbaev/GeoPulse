namespace GeoPulse.AI
{
    /// <summary>
    /// Настройки чат-модели (секция AI:Chat). Локально — Ollama (qwen3:8b),
    /// в проде — DeepSeek (deepseek-chat); оба OpenAI-совместимы.
    /// </summary>
    public sealed class AiChatOptions
    {
        /// <summary>OpenAI-совместимый endpoint (например http://ollama:11434/v1 или https://api.deepseek.com/v1).</summary>
        public string Endpoint { get; set; } = "http://localhost:11434/v1";

        /// <summary>API-ключ (для Ollama не требуется — допускается любое значение).</summary>
        public string ApiKey { get; set; } = "ollama";

        /// <summary>Имя модели.</summary>
        public string Model { get; set; } = "qwen3:8b";

        /// <summary>
        /// Отключить режим размышлений (&lt;think&gt;) у локальных thinking-моделей (qwen3:8b):
        /// в запрос уходит <c>reasoning_effort: "none"</c> (ChatOptions.Reasoning =
        /// ReasoningEffort.None). Нужно для 1C-сценариев: длинный &lt;think&gt; съедает лимит
        /// вывода и tool_calls не формируются. Прод-провайдер (deepseek-chat) этот параметр
        /// не использует, поэтому по умолчанию false и включается только в локальном контуре.
        /// </summary>
        public bool DisableThinking { get; set; }
    }

    /// <summary>
    /// Настройки генератора эмбеддингов (секция AI:Embedding). Модель по умолчанию —
    /// мультиязычная bge-m3 (1024), одинаково работающая с русскими запросами и
    /// англоязычными отчётами; в проде — настраиваемый OpenAI-совместимый endpoint.
    /// </summary>
    public sealed class AiEmbeddingOptions
    {
        /// <summary>OpenAI-совместимый endpoint.</summary>
        public string Endpoint { get; set; } = "http://localhost:11434/v1";

        /// <summary>API-ключ.</summary>
        public string ApiKey { get; set; } = "ollama";

        /// <summary>Имя модели эмбеддингов.</summary>
        public string Model { get; set; } = "bge-m3";

        /// <summary>
        /// Размерность вектора (должна совпадать с коллекцией Qdrant); при несовпадении
        /// <see cref="QdrantCollectionInitializer"/> пересоздаёт коллекцию под это значение.
        /// </summary>
        public int Dimensions { get; set; } = 1024;
    }

    /// <summary>
    /// Настройки поиска по документам (секция AI:Search). Порог <c>ScoreThreshold</c>
    /// отсекает низкорелевантные чанки: они не попадают в контекст LLM, что снижает
    /// риск галлюцинаций RAG-ответов.
    /// </summary>
    public sealed class AiSearchOptions
    {
        /// <summary>
        /// Минимальная близость чанка (cosine similarity, 0..1); всё, что ниже, отбрасывается.
        /// Значение по умолчанию 0.48: компромисс между кросс-языковыми совпадениями <c>bge-m3</c>
        /// (русский запрос → английский отчёт) и шумными чанками со score ~0.45, которые иначе
        /// попадают в контекст на нерелевантных запросах вроде «2+2 ?».
        /// </summary>
        public float ScoreThreshold { get; set; } = 0.48f;
    }

    /// <summary>
    /// Настройки Advanced RAG (секция <c>AI:Rag</c>): условное переписывание запроса (LLM) перед
    /// поиском и легковесный ONNX cross-encoder реранкер кандидатов Qdrant.
    /// </summary>
    public sealed class AiRagOptions
    {
        /// <summary>
        /// Включить условное переписывание follow-up/карточного запроса в один самодостаточный
        /// английский поисковый запрос. Срабатывает только при наличии истории диалога или
        /// выбранного на карте месторождения (<c>Field</c>) и никогда — для 1C-интента и
        /// одиночных вопросов, поэтому single-turn запросы не платят лишнюю LLM-латентность.
        /// </summary>
        public bool EnableQueryRewrite { get; set; } = true;

        /// <summary>Таймаут переписывания запроса (секунды); при превышении — fallback на оригинал.</summary>
        public int QueryRewriteTimeoutSeconds { get; set; } = 4;

        /// <summary>
        /// Включить cross-encoder реранкер. Если модель на диске отсутствует, поиск автоматически
        /// откатывается на стандартный Qdrant TopK/ScoreThreshold без ошибок.
        /// </summary>
        public bool EnableReranker { get; set; } = true;

        /// <summary>
        /// Каталог с файлами реранкера (<c>model.onnx</c> + <c>vocab.txt</c>). Относительный путь
        /// разрешается от каталога приложения (<see cref="System.AppContext.BaseDirectory"/>).
        /// </summary>
        public string RerankerModelPath { get; set; } = "models/reranker";

        /// <summary>Сколько кандидатов запрашивать из Qdrant перед реранжированием.</summary>
        public int RerankerCandidateTopK { get; set; } = 15;

        /// <summary>Минимальный cosine score кандидата Qdrant для реранкера (ниже — отбрасывается).</summary>
        public float RerankerMinScore { get; set; } = 0.25f;
    }

    /// <summary>Настройки подключения к Qdrant (секция Qdrant).</summary>
    public sealed class QdrantOptions
    {
        /// <summary>Хост Qdrant.</summary>
        public string Host { get; set; } = "localhost";

        /// <summary>gRPC-порт (6334).</summary>
        public int Port { get; set; } = 6334;

        /// <summary>Использовать HTTPS.</summary>
        public bool UseHttps { get; set; }

        /// <summary>Имя коллекции документов.</summary>
        public string Collection { get; set; } = "geopulse_docs";
    }
}
