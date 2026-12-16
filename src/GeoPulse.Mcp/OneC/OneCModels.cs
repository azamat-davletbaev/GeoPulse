namespace GeoPulse.Mcp.OneC
{
    /// <summary>Складской остаток из 1C:Equipment (ЭЦН, НКТ, задвижки...).</summary>
    /// <param name="Code">Код номенклатуры.</param>
    /// <param name="Name">Наименование.</param>
    /// <param name="Category">Категория (ESP/tubing/valves/...).</param>
    /// <param name="Unit">Единица измерения.</param>
    /// <param name="Quantity">Доступный остаток.</param>
    /// <param name="Reserved">В резерве.</param>
    /// <param name="Warehouse">Склад.</param>
    /// <param name="WellOrField">Привязка к скважине/месторождению (если задана).</param>
    public sealed record WarehouseStockItem(
        string Code,
        string Name,
        string Category,
        string Unit,
        double Quantity,
        double Reserved,
        string Warehouse,
        string? WellOrField);

    /// <summary>Заявка на ремонт скважины / закупку оборудования (документ 1C).</summary>
    /// <param name="Number">Номер документа.</param>
    /// <param name="CreatedAt">Дата создания (ISO-8601).</param>
    /// <param name="OrderType">Тип (workover/procurement/...).</param>
    /// <param name="Status">Статус.</param>
    /// <param name="WellOrField">Скважина/месторождение.</param>
    /// <param name="Equipment">Оборудование/работа.</param>
    /// <param name="Quantity">Количество.</param>
    /// <param name="Priority">Приоритет.</param>
    public sealed record MaintenanceOrder(
        string Number,
        string CreatedAt,
        string OrderType,
        string Status,
        string WellOrField,
        string Equipment,
        double Quantity,
        string Priority);
}
