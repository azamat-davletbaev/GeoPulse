namespace GeoPulse.Mcp.Ports
{
    /// <summary>
    /// Порт прогноза добычи (реализация — адаптер в WebAPI поверх существующего
    /// <c>ForecastService</c>, возвращающий компактную сводку ОИЗ/темпа падения).
    /// </summary>
    public interface IProductionForecastService
    {
        /// <summary>Прогноз по скважине (wellId задан) или по месторождению (wellId = null).</summary>
        Task<ProductionForecastSummary?> GetForecastAsync(
            int? wellId,
            string mode,
            string? cutoffDate,
            CancellationToken cancellationToken = default);
    }
}
