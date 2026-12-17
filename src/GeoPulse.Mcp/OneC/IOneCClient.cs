namespace GeoPulse.Mcp.OneC
{
    /// <summary>
    /// Порт к 1C:Enterprise: чтение остатков/заявок (HTTP-сервис <c>/hs/</c> или OData GET) и
    /// создание непроведённого черновика заявки (<c>POST /orders</c> в <c>/hs/</c>-режиме).
    /// Абстракция позволяет подменить реальный HTTP-клиент встроенным mock/demo-провайдером
    /// и тестами без изменения инструментов.
    /// </summary>
    public interface IOneCClient
    {
        /// <summary>Остатки на складе (насосы/клапаны), опционально по категории и скважине/полю.</summary>
        Task<IReadOnlyList<WarehouseStockItem>> GetWarehouseStockAsync(
            string? itemCategory,
            string? field,
            CancellationToken cancellationToken = default);

        /// <summary>Заявки на ремонт скважин / закупку оборудования, опционально по скважине/полю и статусу.</summary>
        Task<IReadOnlyList<MaintenanceOrder>> GetMaintenanceOrdersAsync(
            string? field,
            string? status,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Создаёт непроведённый черновик заявки (<c>Status="Черновик"</c>, <c>Posted = false</c>).
        /// <paramref name="orderType"/> — <c>issue</c> (выдача со склада) или <c>procurement</c> (закупка).
        /// </summary>
        Task<MaintenanceOrder> CreateMaintenanceOrderAsync(
            string orderType,
            string wellOrField,
            string equipment,
            double quantity,
            string priority,
            CancellationToken cancellationToken = default);
    }
}
