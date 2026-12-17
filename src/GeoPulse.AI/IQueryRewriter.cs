namespace GeoPulse.AI
{
    /// <summary>
    /// Ход истории диалога для переписывания follow-up запроса: <see cref="Role"/> — <c>user</c>
    /// или <c>assistant</c>, <see cref="Text"/> — текст сообщения.
    /// </summary>
    public sealed record ChatTurn(string Role, string Text);

    /// <summary>
    /// Переписывает пользовательский follow-up вопрос в один самодостаточный английский поисковый
    /// запрос для retrieval (Qdrant + cross-encoder). При ошибке/таймауте/пустом ответе обязан
    /// вернуть исходный вопрос, чтобы падение переписывания не деградировало RAG-ответ.
    /// </summary>
    public interface IQueryRewriter
    {
        /// <summary>Переписывает вопрос с учётом истории диалога и контекста месторождения.</summary>
        /// <param name="question">Исходный вопрос пользователя.</param>
        /// <param name="history">Предыдущие ходы диалога (может быть null/пустым).</param>
        /// <param name="field">Выбранное на карте месторождение (может быть null).</param>
        /// <param name="cancellationToken">Токен отмены.</param>
        /// <returns>Самодостаточный поисковый запрос либо исходный вопрос при неуспехе.</returns>
        Task<string> RewriteAsync(
            string question,
            IReadOnlyList<ChatTurn>? history,
            string? field,
            CancellationToken cancellationToken = default);
    }
}
