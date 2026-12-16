namespace GeoPulse.Mcp.OneC
{
    /// <summary>
    /// Встроенный demo/mock-провайдер 1C: реалистичные остатки склада (ЭЦН, НКТ, задвижки)
    /// и заявки на ремонт/закупку. Используется, когда <c>OneC:BaseUrl</c> пуст.
    /// </summary>
    public sealed class MockOneCClient : IOneCClient
    {
        private static readonly IReadOnlyList<WarehouseStockItem> Stock =
            new List<WarehouseStockItem>
            {
                new("ЭЦН-5-35-1200", "Установка электроцентробежного насоса ЭЦН 5-35-1200", "ESP", "шт", 6, 1, "Склад А (Волга)", "VOLVE"),
                new("ЭЦН-5-50-1500", "Установка ЭЦН 5-50-1500", "ESP", "шт", 3, 1, "Склад А (Волга)", "VOLVE"),
                new("ЭЦН-10-100-2000", "Установка ЭЦН 10-100-2000", "ESP", "шт", 2, 0, "Склад Б (Север)", null),
                new("НКТ-89x6.5", "Труба насосно-компрессорная 89×6.5 мм", "tubing", "м", 1480, 220, "Склад А (Волга)", "VOLVE"),
                new("НКТ-73x5.5", "Труба насосно-компрессорная 73×5.5 мм", "tubing", "м", 960, 120, "Склад Б (Север)", null),
                new("ЗМС-65x210", "Задвижка ЗМС 65×210", "valves", "шт", 14, 2, "Склад А (Волга)", null),
                new("ЗКС-65x210", "Задвижка ЗКС 65×210", "valves", "шт", 9, 1, "Склад Б (Север)", "VOLVE"),
                new("КШ-65x210", "Кран шаровой КШ 65×210", "valves", "шт", 5, 0, "Склад А (Волга)", null)
            };

        private static readonly IReadOnlyList<MaintenanceOrder> Orders =
            new List<MaintenanceOrder>
            {
                new("ТР-000421", "2026-11-18", "workover", "ВРаботе", "VOLVE / 15-9-F-12", "Замена ЭЦН 5-35-1200", 1, "Высокий"),
                new("ТР-000422", "2026-11-25", "workover", "Открыт", "VOLVE / 15-9-F-14", "Подъём НКТ, ревизия задвижки", 1, "Средний"),
                new("ЗК-000155", "2026-12-01", "procurement", "Открыт", "VOLVE", "Закупка НКТ 89×6.5 (220 м)", 220, "Средний"),
                new("ЗК-000156", "2026-12-05", "procurement", "Согласование", "VOLVE", "Закупка ЭЦН 5-50-1500 (2 шт)", 2, "Высокий"),
                new("ТР-000423", "2026-12-09", "workover", "Закрыт", "VOLVE / 15-9-F-11", "Гидродинамическая обработка призабойной зоны", 1, "Низкий"),
                new("ЗК-000157", "2026-12-12", "procurement", "Открыт", "VOLVE", "Закупка задвижек ЗМС 65×210 (4 шт)", 4, "Средний")
            };

        /// <inheritdoc />
        public Task<IReadOnlyList<WarehouseStockItem>> GetWarehouseStockAsync(
            string? itemCategory,
            string? field,
            CancellationToken cancellationToken = default)
        {
            var query = Stock.AsEnumerable();

            if (!string.IsNullOrWhiteSpace(itemCategory))
            {
                var category = itemCategory.Trim();
                query = query.Where(item => Matches(item.Category, category) || Matches(item.Name, category));
            }

            if (!string.IsNullOrWhiteSpace(field))
            {
                var target = field.Trim();
                query = query.Where(item => item.WellOrField is null || Matches(item.WellOrField, target));
            }

            return Task.FromResult<IReadOnlyList<WarehouseStockItem>>(query.Take(20).ToList());
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<MaintenanceOrder>> GetMaintenanceOrdersAsync(
            string? field,
            string? status,
            CancellationToken cancellationToken = default)
        {
            var query = Orders.AsEnumerable();

            if (!string.IsNullOrWhiteSpace(field))
            {
                var target = field.Trim();
                query = query.Where(order => Matches(order.WellOrField, target));
            }

            if (!string.IsNullOrWhiteSpace(status))
            {
                var target = status.Trim();
                query = query.Where(order => Matches(order.Status, target));
            }

            return Task.FromResult<IReadOnlyList<MaintenanceOrder>>(query.Take(20).ToList());
        }

        private static bool Matches(string? value, string target) =>
            value is not null && value.Contains(target, StringComparison.OrdinalIgnoreCase);
    }
}
