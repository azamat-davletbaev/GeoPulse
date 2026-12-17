namespace GeoPulse.Mcp.OneC
{
    /// <summary>
    /// Встроенный demo/mock-провайдер 1C: остатки склада Volve (насос ППД, газлифтный и устьевой
    /// клапаны) и заявки на ремонт/закупку. Используется, когда <c>OneC:BaseUrl</c> пуст.
    /// Созданные черновики заявок хранятся в потокобезопасном in-memory списке.
    /// </summary>
    public sealed class MockOneCClient : IOneCClient
    {
        private const string DraftStatus = "Черновик";
        private const string IssueOrderType = "issue";
        private const string ProcurementOrderType = "procurement";
        private const string VolveWarehouse = "Склад А (Волга)";

        private static readonly IReadOnlyList<WarehouseStockItem> Stock =
            new List<WarehouseStockItem>
            {
                new("ППД-001", "Water Injection Pump", "pumps", "шт", 0, 0, VolveWarehouse, "VOLVE"),
                new("ГЛК-001", "Gas Lift Valve", "valves", "шт", 3, 0, VolveWarehouse, "VOLVE"),
                new("УЗ-001", "Wellhead Valve", "valves", "шт", 2, 0, VolveWarehouse, "VOLVE")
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

        private readonly List<MaintenanceOrder> _drafts = new();
        private readonly object _draftsLock = new();
        private int _issueSequence;
        private int _procurementSequence;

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
            var query = SnapshotOrders().AsEnumerable();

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

        /// <inheritdoc />
        public Task<MaintenanceOrder> CreateMaintenanceOrderAsync(
            string orderType,
            string wellOrField,
            string equipment,
            double quantity,
            string priority,
            CancellationToken cancellationToken = default)
        {
            var normalizedType = NormalizeOrderType(orderType);

            MaintenanceOrder created;
            lock (_draftsLock)
            {
                int sequence;
                string prefix;
                if (normalizedType == IssueOrderType)
                {
                    sequence = ++_issueSequence;
                    prefix = "ВЗ";
                }
                else
                {
                    sequence = ++_procurementSequence;
                    prefix = "ЗК";
                }

                created = new MaintenanceOrder(
                    $"{prefix}-{sequence:D6}",
                    DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    normalizedType,
                    DraftStatus,
                    wellOrField,
                    equipment,
                    quantity,
                    priority ?? string.Empty);
                _drafts.Add(created);
            }

            return Task.FromResult(created);
        }

        private IReadOnlyList<MaintenanceOrder> SnapshotOrders()
        {
            lock (_draftsLock)
            {
                return Orders.Concat(_drafts).ToList();
            }
        }

        private static string NormalizeOrderType(string orderType)
        {
            if (string.Equals(orderType, IssueOrderType, StringComparison.OrdinalIgnoreCase))
            {
                return IssueOrderType;
            }

            if (string.Equals(orderType, ProcurementOrderType, StringComparison.OrdinalIgnoreCase))
            {
                return ProcurementOrderType;
            }

            throw new ArgumentException(
                $"Недопустимый тип заявки 1C «{orderType}»: ожидается {IssueOrderType} или {ProcurementOrderType}.",
                nameof(orderType));
        }

        private static bool Matches(string? value, string target) =>
            value is not null && value.Contains(target, StringComparison.OrdinalIgnoreCase);
    }
}
