namespace GeoPulse.Mcp.Ports
{
    /// <summary>
    /// Порт read-only чтения подробной карточки ствола SODIR из PostgreSQL
    /// (<c>sodir_wellbores</c> + <c>sodir_wellbore_formation_tops</c>) для инструмента
    /// <c>get_wellbore_info</c>.
    /// </summary>
    public interface ISodirWellboreReader
    {
        /// <summary>
        /// Карточка ствола по имени (<c>25/11-8</c>, <c>17/4-1</c>, <c>15/9-F-12</c>; регистр не важен)
        /// или по коду НПД, если запрос числовой. Возвращает <c>null</c>, если ствол не найден.
        /// </summary>
        /// <param name="wellboreQuery">Имя ствола или числовой код НПД.</param>
        /// <param name="cancellationToken">Токен отмены.</param>
        Task<WellboreInfo?> GetWellboreInfoAsync(
            string wellboreQuery,
            CancellationToken cancellationToken = default);
    }
}
