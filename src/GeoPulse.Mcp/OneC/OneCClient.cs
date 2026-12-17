using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using GeoPulse.Mcp.Options;
using Microsoft.Extensions.Logging;

namespace GeoPulse.Mcp.OneC
{
    /// <summary>
    /// Клиент 1C:Enterprise. Поддерживает два режима:
    /// <list type="bullet">
    /// <item>HTTP-сервис (<c>/hs/</c>): <c>GET /stock</c>, <c>GET /orders</c> (чтение) и
    /// <c>POST /orders</c> (создание непроведённого черновика <c>Status="Черновик"</c>);</item>
    /// <item>OData (когда <see cref="OneCOptions.BaseUrl"/> не содержит <c>/hs/</c>): read-only
    /// OData GET с allow-list сущностей и фиксированным <c>$top ≤ 20</c>.</item>
    /// </list>
    /// Таймаут любого запроса ≤ 5 с, Basic или Bearer-аутентификация. Имена сущностей и поля
    /// <c>$select</c> не приходят извне — заданы константами.
    /// </summary>
    public sealed class OneCClient : IOneCClient
    {
        /// <summary>Имя именованного HttpClient в DI.</summary>
        public const string HttpClientName = "OneC";

        /// <summary>Сущность складских остатков (разрешена к чтению).</summary>
        public const string WarehouseStockEntity = "Catalog_WarehouseStock";

        /// <summary>Сущность заявок на ремонт/закупку (разрешена к чтению).</summary>
        public const string MaintenanceOrderEntity = "Document_MaintenanceOrder";

        private const string StockSelect =
            "Code,Description,Category,Unit,Quantity,Reserved,Warehouse,WellOrField";

        private const string OrderSelect =
            "Number,Date,OrderType,Status,WellOrField,Equipment,Quantity,Priority";

        // HTTP-сервис 1C (/hs/): эндпоинты и статус непроведённого черновика заявки.
        private const string StockEndpoint = "stock";
        private const string OrdersEndpoint = "orders";
        private const string DraftOrderStatus = "Черновик";
        private const string IssueOrderType = "issue";
        private const string ProcurementOrderType = "procurement";

        /// <summary>Белый список сущностей, доступных для OData GET.</summary>
        public static readonly IReadOnlySet<string> AllowedEntitySets =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                WarehouseStockEntity,
                MaintenanceOrderEntity
            };

        // Отправляем кириллицу (например, Status="Черновик") как есть, без \uXXXX-экранирования.
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private readonly IHttpClientFactory _httpClientFactory;
        private readonly OneCOptions _options;
        private readonly ILogger<OneCClient> _logger;

        /// <summary>Конструктор.</summary>
        public OneCClient(
            IHttpClientFactory httpClientFactory,
            OneCOptions options,
            ILogger<OneCClient> logger)
        {
            _httpClientFactory = httpClientFactory;
            _options = options;
            _logger = logger;
        }

        /// <summary>
        /// Режим HTTP-сервиса 1C (<c>/hs/</c>): BaseUrl содержит <c>/hs/</c> (например
        /// <c>http://host/geopulse_erp/hs/geopulse</c>). Иначе используется OData.
        /// </summary>
        private bool IsHsService =>
            _options.BaseUrl.Contains("/hs/", StringComparison.OrdinalIgnoreCase);

        /// <summary>Проверяет, разрешена ли сущность к чтению (allow-list).</summary>
        public static bool IsEntityAllowed(string entitySet) => AllowedEntitySets.Contains(entitySet);

        /// <inheritdoc />
        public async Task<IReadOnlyList<WarehouseStockItem>> GetWarehouseStockAsync(
            string? itemCategory,
            string? field,
            CancellationToken cancellationToken = default)
        {
            if (IsHsService)
            {
                using var hsDocument = await SendAsync(
                    HttpMethod.Get,
                    BuildHsUrl(StockEndpoint),
                    jsonBody: null,
                    cancellationToken).ConfigureAwait(false);

                // HTTP-сервис отдаёт полный список — фильтруем на клиенте.
                return FilterStock(ParseWarehouseStock(hsDocument), itemCategory, field);
            }

            var filters = new List<string>();
            AddFilter(filters, "Category", itemCategory);
            AddFilter(filters, "WellOrField", field);

            using var document = await SendAsync(
                HttpMethod.Get,
                BuildRequestUrl(WarehouseStockEntity, filters, StockSelect),
                jsonBody: null,
                cancellationToken).ConfigureAwait(false);

            return ParseWarehouseStock(document);
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<MaintenanceOrder>> GetMaintenanceOrdersAsync(
            string? field,
            string? status,
            CancellationToken cancellationToken = default)
        {
            if (IsHsService)
            {
                using var hsDocument = await SendAsync(
                    HttpMethod.Get,
                    BuildHsUrl(OrdersEndpoint),
                    jsonBody: null,
                    cancellationToken).ConfigureAwait(false);

                // HTTP-сервис отдаёт полный список — фильтруем на клиенте.
                return FilterOrders(ParseMaintenanceOrders(hsDocument), field, status);
            }

            var filters = new List<string>();
            AddFilter(filters, "WellOrField", field);
            AddFilter(filters, "Status", status);

            using var document = await SendAsync(
                HttpMethod.Get,
                BuildRequestUrl(MaintenanceOrderEntity, filters, OrderSelect),
                jsonBody: null,
                cancellationToken).ConfigureAwait(false);

            return ParseMaintenanceOrders(document);
        }

        /// <inheritdoc />
        public async Task<MaintenanceOrder> CreateMaintenanceOrderAsync(
            string orderType,
            string wellOrField,
            string equipment,
            double quantity,
            string priority,
            CancellationToken cancellationToken = default)
        {
            if (!IsHsService)
            {
                throw new NotSupportedException(
                    "Создание черновика заявки в 1C поддерживается только для HTTP-сервиса (/hs/).");
            }

            // Статус «Черновик» + гарантия сервиса: документ создаётся непроведённым (Posted = false).
            var normalizedType = NormalizeOrderType(orderType);
            var httpPriority = priority ?? string.Empty;
            var jsonBody = JsonSerializer.Serialize(new
            {
                OrderType = normalizedType,
                Status = DraftOrderStatus,
                WellOrField = wellOrField,
                Equipment = equipment,
                Quantity = quantity,
                Priority = httpPriority
            }, JsonOptions);

            using var document = await SendAsync(
                HttpMethod.Post,
                BuildHsUrl(OrdersEndpoint),
                jsonBody,
                cancellationToken).ConfigureAwait(false);

            return ParseCreatedOrder(
                document,
                normalizedType,
                wellOrField,
                equipment,
                quantity,
                httpPriority);
        }

        private string BuildRequestUrl(string entitySet, IReadOnlyList<string> filters, string select)
        {
            if (!IsEntityAllowed(entitySet))
            {
                throw new InvalidOperationException($"Сущность 1C «{entitySet}» не входит в allow-list.");
            }

            var builder = new StringBuilder();
            builder.Append(_options.BaseUrl.TrimEnd('/'));
            builder.Append('/').Append(entitySet);
            builder.Append("?$format=json&$top=").Append(_options.EffectiveTop);
            builder.Append("&$select=").Append(select);
            if (filters.Count > 0)
            {
                builder.Append("&$filter=").Append(Uri.EscapeDataString(string.Join(" and ", filters)));
            }

            return builder.ToString();
        }

        private static void AddFilter(ICollection<string> filters, string property, string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            // Экранирование одинарной кавычки в OData-литерале: ' → ''.
            var escaped = value.Trim().Replace("'", "''");
            filters.Add($"{property} eq '{escaped}'");
        }

        private async Task<JsonDocument> SendAsync(
            HttpMethod method,
            string url,
            string? jsonBody,
            CancellationToken cancellationToken)
        {
            var http = _httpClientFactory.CreateClient(HttpClientName);
            using var request = new HttpRequestMessage(method, url);
            request.Headers.Accept.ParseAdd("application/json");

            if (jsonBody is not null)
            {
                request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
            }

            ApplyAuthorization(request);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(_options.EffectiveTimeout);

            _logger.LogDebug("1C {Method} {Url}", method.Method, url);

            try
            {
                using var response = await http
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                    .ConfigureAwait(false);
                response.EnsureSuccessStatusCode();

                var content = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
                return string.IsNullOrWhiteSpace(content)
                    ? JsonDocument.Parse("{}")
                    : JsonDocument.Parse(content);
            }
            catch (HttpRequestException ex)
            {
                // 1C недоступна (сеть/HTTP-статус): превращаем «сырое» исключение в понятное
                // структурированное сообщение, чтобы инструмент вернул модели осмысленный ответ.
                _logger.LogWarning(ex, "1C: HTTP-ошибка запроса {Method} {Url}", method.Method, url);
                var reason = ex.StatusCode is { } status
                    ? $"HTTP {(int)status} ({status})"
                    : "ошибка сети";
                throw new InvalidOperationException(
                    $"1C недоступна: {reason} при запросе {method.Method} {url}. " +
                    "Проверьте OneC:BaseUrl и доступность сервиса 1С.",
                    ex);
            }
            catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                // Таймаут (а не отмена вызывающей стороной): при истечении linked-токена
                // HttpClient бросает TaskCanceledException. Не даём ему всплыть как отмена.
                _logger.LogWarning(ex, "1C: таймаут запроса {Method} {Url}", method.Method, url);
                throw new InvalidOperationException(
                    $"1C недоступна: превышен таймаут {_options.EffectiveTimeout.TotalSeconds:0} с " +
                    $"при запросе {method.Method} {url}. Проверьте доступность сервиса 1С.",
                    ex);
            }
        }

        private void ApplyAuthorization(HttpRequestMessage request)
        {
            if (!string.IsNullOrWhiteSpace(_options.Token))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.Token);
            }
            else if (!string.IsNullOrWhiteSpace(_options.Username))
            {
                var raw = $"{_options.Username}:{_options.Password}";
                request.Headers.Authorization = new AuthenticationHeaderValue(
                    "Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(raw)));
            }
        }

        private string BuildHsUrl(string endpoint) =>
            $"{_options.BaseUrl.TrimEnd('/')}/{endpoint}";

        private IReadOnlyList<WarehouseStockItem> FilterStock(
            IReadOnlyList<WarehouseStockItem> items,
            string? itemCategory,
            string? field)
        {
            var query = items.AsEnumerable();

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

            return query.Take(_options.EffectiveTop).ToList();
        }

        private IReadOnlyList<MaintenanceOrder> FilterOrders(
            IReadOnlyList<MaintenanceOrder> orders,
            string? field,
            string? status)
        {
            var query = orders.AsEnumerable();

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

            return query.Take(_options.EffectiveTop).ToList();
        }

        private static bool Matches(string? value, string target) =>
            value is not null && value.Contains(target, StringComparison.OrdinalIgnoreCase);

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

        private static MaintenanceOrder ParseCreatedOrder(
            JsonDocument document,
            string orderType,
            string wellOrField,
            string equipment,
            double quantity,
            string priority)
        {
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("value", out var value)
                && value.ValueKind == JsonValueKind.Object)
            {
                root = value;
            }

            if (root.ValueKind != JsonValueKind.Object)
            {
                return BuildCreatedOrder(orderType, wellOrField, equipment, quantity, priority, null, null, null);
            }

            return BuildCreatedOrder(
                orderType,
                wellOrField,
                equipment,
                quantity,
                priority,
                NullIfEmpty(GetString(root, "Number")),
                NullIfEmpty(GetString(root, "Date")),
                NullIfEmpty(GetString(root, "Status")));
        }

        private static MaintenanceOrder BuildCreatedOrder(
            string orderType,
            string wellOrField,
            string equipment,
            double quantity,
            string priority,
            string? number,
            string? date,
            string? status) =>
            new(
                number ?? string.Empty,
                string.IsNullOrWhiteSpace(date)
                    ? DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
                    : date,
                orderType,
                string.IsNullOrWhiteSpace(status) ? DraftOrderStatus : status,
                wellOrField,
                equipment,
                quantity,
                priority);

        private static IReadOnlyList<WarehouseStockItem> ParseWarehouseStock(JsonDocument document)
        {
            if (!TryGetArrayPayload(document, out var value))
            {
                return Array.Empty<WarehouseStockItem>();
            }

            var result = new List<WarehouseStockItem>();
            foreach (var element in value.EnumerateArray())
            {
                result.Add(new WarehouseStockItem(
                    GetString(element, "Code"),
                    GetString(element, "Description"),
                    GetString(element, "Category"),
                    GetString(element, "Unit"),
                    GetDouble(element, "Quantity"),
                    GetDouble(element, "Reserved"),
                    GetString(element, "Warehouse"),
                    NullIfEmpty(GetString(element, "WellOrField"))));
            }

            return result;
        }

        private static IReadOnlyList<MaintenanceOrder> ParseMaintenanceOrders(JsonDocument document)
        {
            if (!TryGetArrayPayload(document, out var value))
            {
                return Array.Empty<MaintenanceOrder>();
            }

            var result = new List<MaintenanceOrder>();
            foreach (var element in value.EnumerateArray())
            {
                result.Add(new MaintenanceOrder(
                    GetString(element, "Number"),
                    GetString(element, "Date"),
                    GetString(element, "OrderType"),
                    GetString(element, "Status"),
                    GetString(element, "WellOrField"),
                    GetString(element, "Equipment"),
                    GetDouble(element, "Quantity"),
                    GetString(element, "Priority")));
            }

            return result;
        }

        /// <summary>
        /// Извлекает массив записей из тела ответа 1C: поддерживает OData-обёртку
        /// <c>{"value":[...]}</c> и «голый» корневой массив <c>[...]</c>.
        /// </summary>
        private static bool TryGetArrayPayload(JsonDocument document, out JsonElement array)
        {
            var root = document.RootElement;

            if (root.ValueKind == JsonValueKind.Array)
            {
                array = root;
                return true;
            }

            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("value", out var value)
                && value.ValueKind == JsonValueKind.Array)
            {
                array = value;
                return true;
            }

            array = default;
            return false;
        }

        private static string GetString(JsonElement element, string property)
        {
            return element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? string.Empty
                : string.Empty;
        }

        private static double GetDouble(JsonElement element, string property)
        {
            if (!element.TryGetProperty(property, out var value))
            {
                return 0;
            }

            if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number))
            {
                return number;
            }

            if (value.ValueKind == JsonValueKind.String
                && double.TryParse(value.GetString(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var parsed))
            {
                return parsed;
            }

            return 0;
        }

        private static string? NullIfEmpty(string value) => string.IsNullOrWhiteSpace(value) ? null : value;
    }
}
