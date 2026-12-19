namespace GeoPulse.Mcp.Ports
{
    /// <summary>
    /// Порт read-only агрегатов по каталогам SODIR (<c>sodir_fields</c> и <c>sodir_licences</c>)
    /// для инструментов <c>get_sodir_fields_summary</c> и <c>get_sodir_licences_summary</c>.
    /// </summary>
    public interface ISodirCatalogReader
    {
        /// <summary>Агрегат по месторождениям SODIR: районы, producing/shut-in и топ-15 месторождений.</summary>
        Task<SodirFieldsSummary> GetFieldsSummaryAsync(CancellationToken cancellationToken = default);

        /// <summary>Агрегат по лицензиям SODIR: активные/неактивные, районы, операторы и список до 15 лицензий.</summary>
        Task<SodirLicencesSummary> GetLicencesSummaryAsync(CancellationToken cancellationToken = default);
    }
}
