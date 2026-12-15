namespace GeoPulse.AI
{
    /// <summary>
    /// Контракт гибридного поиска по чанкам описаний месторождений (коллекция Qdrant
    /// <c>geopulse_docs</c>). Выделен в интерфейс, чтобы RAG-эндпоинт можно было
    /// тестировать подменой поиска — без Qdrant и модели эмбеддингов.
    /// </summary>
    public interface IDocumentSearchService
    {
        /// <summary>Ищет ближайшие чанки и опционально фильтрует по имени месторождения/ключевому слову.</summary>
        /// <param name="query">Поисковый запрос.</param>
        /// <param name="topK">Число результатов.</param>
        /// <param name="fieldName">Точное имя месторождения (payload field_name) для фильтра.</param>
        /// <param name="scoreThreshold">
        /// Порог близости: чанки с меньшим score отбрасываются. <c>null</c> — взять из конфигурации
        /// (<c>AI:Search:ScoreThreshold</c>).
        /// </param>
        /// <param name="cancellationToken">Токен отмены.</param>
        Task<IReadOnlyList<DocumentSearchResult>> SearchAsync(
            string query,
            int topK = 5,
            string? fieldName = null,
            float? scoreThreshold = 0.55f,
            CancellationToken cancellationToken = default);
    }
}
