namespace GeoPulse.AI
{
    /// <summary>
    /// Cross-encoder реранкер кандидатов поиска: оценивает пары (запрос, чанк) и возвращает
    /// оценку релевантности 0..1 для каждой пары. Реализация обязана безопасно деградировать:
    /// при недоступной модели <see cref="IsAvailable"/> = false, а поиск откатывается на
    /// стандартный Qdrant TopK/ScoreThreshold.
    /// </summary>
    public interface IReranker
    {
        /// <summary>Реранкер загружен и готов к скорингу.</summary>
        bool IsAvailable { get; }

        /// <summary>Оценивает релевантность каждого документа запросу (порядок сохраняется).</summary>
        /// <param name="query">Поисковый запрос.</param>
        /// <param name="documents">Тексты кандидатов (чанков).</param>
        /// <param name="cancellationToken">Токен отмены.</param>
        /// <returns>Массив оценок той же длины, что <paramref name="documents"/>.</returns>
        Task<double[]> ScoreAsync(
            string query,
            IReadOnlyList<string> documents,
            CancellationToken cancellationToken = default);
    }
}
