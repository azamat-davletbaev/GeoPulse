namespace GeoPulse.Mcp.Ports
{
    /// <summary>
    /// Порт чтения метрик добычи (реализация — в WebAPI поверх существующих
    /// <c>IMonthlyProductionReader</c> и ClickHouse-таблицы SODIR). Домен инструментов
    /// не зависит от контроллеров и источников данных.
    /// </summary>
    public interface IProductionMetricsService
    {
        /// <summary>Метрики одной скважины Volve по внутреннему id и имени.</summary>
        Task<ProductionMetrics?> GetVolveWellMetricsAsync(
            int wellId,
            string wellName,
            CancellationToken cancellationToken = default);

        /// <summary>Метрики месторождения SODIR по имени (carrier_name в gp.field_production_monthly).</summary>
        Task<ProductionMetrics?> GetSodirFieldMetricsAsync(
            string field,
            CancellationToken cancellationToken = default);
    }
}
