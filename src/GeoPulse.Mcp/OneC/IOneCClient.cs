namespace GeoPulse.Mcp.OneC
{
    /// <summary>
    /// Read-only порт к 1C:Enterprise (OData GET). Абстракция позволяет подменить реальный
    /// HTTP-клиент встроенным mock/demo-провайдером и тестами без изменения инструментов.
    /// </summary>
    public interface IOneCClient
    {
        /// <summary>Остатки на складе (ЭЦН/НКТ/задвижки), опционально по категории и скважине/полю.</summary>
        Task<IReadOnlyList<WarehouseStockItem>> GetWarehouseStockAsync(
            string? itemCategory,
            string? field,
            CancellationToken cancellationToken = default);

        /// <summary>Заявки на ремонт скважин / закупку оборудования, опционально по скважине/полю и статусу.</summary>
        Task<IReadOnlyList<MaintenanceOrder>> GetMaintenanceOrdersAsync(
            string? field,
            string? status,
            CancellationToken cancellationToken = default);
    }
}
