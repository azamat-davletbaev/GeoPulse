using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using GeoPulse.Mcp.Options;
using Microsoft.Extensions.Logging;

namespace GeoPulse.Mcp.OneC
{
    /// <summary>
    /// Read-only OData-клиент 1C:Enterprise. Только HTTP GET, жёсткий allow-list сущностей,
    /// фиксированный <c>$top ≤ 20</c>, таймаут ≤ 5 с, Basic или Bearer-аутентификация.
    /// Имена сущностей и поля <c>$select</c> не приходят извне — заданы константами.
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

        /// <summary>Белый список сущностей, доступных для OData GET.</summary>
        public static readonly IReadOnlySet<string> AllowedEntitySets =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                WarehouseStockEntity,
                MaintenanceOrderEntity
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

        /// <summary>Проверяет, разрешена ли сущность к чтению (allow-list).</summary>
        public static bool IsEntityAllowed(string entitySet) => AllowedEntitySets.Contains(entitySet);

        /// <inheritdoc />
        public async Task<IReadOnlyList<WarehouseStockItem>> GetWarehouseStockAsync(
            string? itemCategory,
            string? field,
            CancellationToken cancellationToken = default)
        {
            var filters = new List<string>();
            AddFilter(filters, "Category", itemCategory);
            AddFilter(filters, "WellOrField", field);

            using var document = await GetJsonAsync(
                BuildRequestUrl(WarehouseStockEntity, filters, StockSelect),
                cancellationToken).ConfigureAwait(false);

            return ParseWarehouseStock(document);
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<MaintenanceOrder>> GetMaintenanceOrdersAsync(
            string? field,
            string? status,
            CancellationToken cancellationToken = default)
        {
            var filters = new List<string>();
            AddFilter(filters, "WellOrField", field);
            AddFilter(filters, "Status", status);

            using var document = await GetJsonAsync(
                BuildRequestUrl(MaintenanceOrderEntity, filters, OrderSelect),
                cancellationToken).ConfigureAwait(false);

            return ParseMaintenanceOrders(document);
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

        private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken cancellationToken)
        {
            var http = _httpClientFactory.CreateClient(HttpClientName);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Accept.ParseAdd("application/json");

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

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(_options.EffectiveTimeout);

            _logger.LogDebug("1C OData GET {Url}", url);

            using var response = await http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            await using var stream = await response.Content.ReadAsStreamAsync(timeoutCts.Token).ConfigureAwait(false);
            return await JsonDocument.ParseAsync(stream, cancellationToken: timeoutCts.Token).ConfigureAwait(false);
        }

        private static IReadOnlyList<WarehouseStockItem> ParseWarehouseStock(JsonDocument document)
        {
            if (!document.RootElement.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array)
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
            if (!document.RootElement.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Array)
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
