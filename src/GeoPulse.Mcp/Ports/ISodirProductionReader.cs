namespace GeoPulse.Mcp.Ports
{
    /// <summary>Порт чтения помесячной добычи SODIR (gp.field_production_monthly) по месторождению.</summary>
    public interface ISodirProductionReader
    {
        /// <summary>Помесячные строки добычи SODIR по имени месторождения (carrier_name).</summary>
        Task<IReadOnlyList<SodirFieldMonthly>> GetMonthlyAsync(
            string field,
            CancellationToken cancellationToken = default);
    }
}
