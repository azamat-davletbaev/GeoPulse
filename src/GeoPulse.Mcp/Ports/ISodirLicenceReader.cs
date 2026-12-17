namespace GeoPulse.Mcp.Ports
{
    /// <summary>
    /// Порт read-only чтения подробной карточки лицензии SODIR из PostgreSQL
    /// (<c>sodir_licences</c> + связанные стволы <c>sodir_wellbores</c>) для инструмента
    /// <c>get_licence_info</c>.
    /// </summary>
    public interface ISodirLicenceReader
    {
        /// <summary>
        /// Карточка лицензии по имени (<c>1174 S</c>, <c>PL 1174 S</c>, <c>1283</c>, <c>PL 1283</c>;
        /// регистр и префикс PL не важны) или по коду <c>NpdidLicence</c>, если запрос числовой.
        /// Возвращает <c>null</c>, если лицензия не найдена.
        /// </summary>
        /// <param name="licenceQuery">Имя лицензии или числовой код НПД.</param>
        /// <param name="cancellationToken">Токен отмены.</param>
        Task<LicenceInfo?> GetLicenceInfoAsync(
            string licenceQuery,
            CancellationToken cancellationToken = default);
    }
}
