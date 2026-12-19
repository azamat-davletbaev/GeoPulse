using System.ComponentModel;
using GeoPulse.Core.Geometry;
using GeoPulse.Core.Models;
using GeoPulse.Core.Repositories;
using GeoPulse.Mcp.Ports;
using GeoPulse.Mcp.Telemetry;
using Microsoft.Extensions.DependencyInjection;

namespace GeoPulse.Mcp.Tools
{
    /// <summary>
    /// Инструмент <c>get_wells_by_field</c>: число скважин месторождения и разбивка по
    /// статусу/категории/оператору. Volve берётся из <see cref="IWellRepository"/> (категория = Type,
    /// статус/оператор недоступны → "n/a"), SODIR — из <see cref="ISodirWellboreRepository"/>
    /// (полные Status/Category/Operator).
    /// </summary>
    public sealed class GeopulseWellTools
    {
        private readonly IServiceScopeFactory _scopeFactory;

        /// <summary>Конструктор.</summary>
        public GeopulseWellTools(IServiceScopeFactory scopeFactory)
        {
            _scopeFactory = scopeFactory;
        }

        /// <summary>Возвращает сводку по скважинам заданного месторождения.</summary>
        [Description("Count wells for a field and break them down by status, category and operator. " +
                     "Works for Volve wells and SODIR fields.")]
        public Task<WellFieldSummary> GetWellsByFieldAsync(
            [Description("Field name, e.g. VOLVE or ALBUSKJELL")] string field,
            [Description("Source contour: auto (default), volve or sodir")] string? source = null,
            CancellationToken cancellationToken = default) =>
            McpToolTelemetry.InvokeAsync("get_wells_by_field", async token =>
            {
                var trimmed = (field ?? string.Empty).Trim();
                if (trimmed.Length == 0)
                {
                    throw new ArgumentException("Field name is required.");
                }

                var contour = string.IsNullOrWhiteSpace(source) ? "auto" : source.Trim().ToLowerInvariant();

                using var scope = _scopeFactory.CreateScope();

                if (contour is "volve" or "auto")
                {
                    var volve = await BuildVolveAsync(scope.ServiceProvider, trimmed, token).ConfigureAwait(false);
                    if (volve is not null)
                    {
                        return volve;
                    }

                    if (contour == "volve")
                    {
                        return Empty(trimmed, "volve");
                    }
                }

                if (contour is "sodir" or "auto")
                {
                    var sodir = await BuildSodirAsync(scope.ServiceProvider, trimmed, token).ConfigureAwait(false);
                    if (sodir is not null)
                    {
                        return sodir;
                    }
                }

                return Empty(trimmed, contour);
            }, cancellationToken);

        /// <summary>
        /// Возвращает все скважины Volve из таблицы <c>wells</c>: внутренний id, код НПД, имя,
        /// месторождение, тип (OP/WI) и статус, выведенный из типа (producing/injection).
        /// </summary>
        [Description("List all Volve wells from the wells catalog: wellId, npdWellBoreCode, name, field, " +
                     "type (OP = producing, WI = water injection) and status. Use this before trajectory, " +
                     "production, forecast or report tools to learn the exact NPD wellbore codes.")]
        public Task<IReadOnlyList<VolveWellSummary>> ListVolveWellsAsync(CancellationToken cancellationToken = default) =>
            McpToolTelemetry.InvokeAsync("list_volve_wells", async token =>
            {
                using var scope = _scopeFactory.CreateScope();
                var repository = scope.ServiceProvider.GetRequiredService<IWellRepository>();
                var wells = await repository.GetAllAsync(token).ConfigureAwait(false);

                return (IReadOnlyList<VolveWellSummary>)wells
                    .OrderBy(well => well.NpdWellBoreCode)
                    .Select(well => new VolveWellSummary(
                        well.Id,
                        well.NpdWellBoreCode,
                        well.Name,
                        well.Field,
                        well.Type,
                        StatusFromType(well.Type)))
                    .ToList();
            }, cancellationToken);

        /// <summary>
        /// Возвращает сводку траектории ствола Volve по коду НПД: число замеров, максимумы
        /// MD/TVD/инклинометра, координаты устья (первая точка по MD) и забоя (последняя).
        /// </summary>
        [Description("Trajectory summary for a Volve well by NPD wellbore code: point count, " +
                     "max measured depth (MD), max true vertical depth (TVD), max inclination, " +
                     "and surface/bottom-hole WGS84 coordinates. Use list_volve_wells first to find the code.")]
        public Task<WellTrajectorySummary> GetWellTrajectorySummaryAsync(
            [Description("Volve NPD wellbore code (e.g. 5351) from list_volve_wells")] int npdWellBoreCode,
            CancellationToken cancellationToken = default) =>
            McpToolTelemetry.InvokeAsync("get_well_trajectory_summary", async token =>
            {
                if (npdWellBoreCode <= 0)
                {
                    throw new ArgumentException("npdWellBoreCode must be a positive NPD wellbore code.");
                }

                using var scope = _scopeFactory.CreateScope();
                var wells = scope.ServiceProvider.GetRequiredService<IWellRepository>();
                var trajectories = scope.ServiceProvider.GetRequiredService<IWellTrajectoryRepository>();
                var well = await wells.GetByNpdWellBoreCodeAsync(npdWellBoreCode, token).ConfigureAwait(false)
                    ?? throw new ArgumentException(
                        $"Скважина Volve с кодом НПД {npdWellBoreCode} не найдена в таблице wells.");

                var points = await trajectories.GetByWellIdAsync(well.Id, token).ConfigureAwait(false);
                var mapTarget = well.Name;
                var forecastTarget = well.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);

                if (points.Count == 0)
                {
                    return new WellTrajectorySummary(
                        well.Id,
                        well.NpdWellBoreCode,
                        well.Name,
                        well.Field,
                        0,
                        null,
                        null,
                        null,
                        null,
                        null,
                        mapTarget,
                        forecastTarget);
                }

                var ordered = points.OrderBy(point => point.Md).ToList();
                var surface = ToCoordinate(ordered[0]);
                var bottom = ToCoordinate(ordered[^1]);

                return new WellTrajectorySummary(
                    well.Id,
                    well.NpdWellBoreCode,
                    well.Name,
                    well.Field,
                    points.Count,
                    ordered.Max(point => point.Md),
                    points.Max(point => point.Tvd),
                    points.Max(point => point.Inclination),
                    surface,
                    bottom,
                    mapTarget,
                    forecastTarget);
            }, cancellationToken);

        private static TrajectoryCoordinate ToCoordinate(WellTrajectory point)
        {
            var (latitude, longitude) = CoordinateTransform.Ed50Utm31ToWgs84(point.Easting, point.Northing);
            return new TrajectoryCoordinate(latitude, longitude);
        }

        private static string StatusFromType(string? type)
        {
            var normalized = (type ?? string.Empty).Trim().ToUpperInvariant();
            return normalized switch
            {
                "OP" => "producing",
                "WI" => "injection",
                "" => "unknown",
                _ => normalized
            };
        }

        private static async Task<WellFieldSummary?> BuildVolveAsync(
            IServiceProvider services,
            string field,
            CancellationToken cancellationToken)
        {
            var repository = services.GetRequiredService<IWellRepository>();
            var wells = await repository.GetAllAsync(cancellationToken).ConfigureAwait(false);
            var matched = wells
                .Where(well => string.Equals(well.Field, field, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (matched.Count == 0)
            {
                return null;
            }

            return new WellFieldSummary(
                field,
                "volve",
                matched.Count,
                new Dictionary<string, int> { ["n/a"] = matched.Count },
                Count(matched.Select(well => (string?)well.Type), "unknown"),
                new Dictionary<string, int> { ["n/a"] = matched.Count });
        }

        private static async Task<WellFieldSummary?> BuildSodirAsync(
            IServiceProvider services,
            string field,
            CancellationToken cancellationToken)
        {
            var repository = services.GetRequiredService<ISodirWellboreRepository>();
            var wellbores = await repository.GetByFieldAsync(field, cancellationToken).ConfigureAwait(false);

            if (wellbores.Count == 0)
            {
                return null;
            }

            return new WellFieldSummary(
                field,
                "sodir",
                wellbores.Count,
                Count(wellbores.Select(wellbore => wellbore.Status), "unknown"),
                Count(wellbores.Select(wellbore => wellbore.Category), "unknown"),
                Count(wellbores.Select(wellbore => wellbore.Operator), "unknown"));
        }

        private static Dictionary<string, int> Count(IEnumerable<string?> values, string fallback)
        {
            var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var value in values)
            {
                var key = string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
                result[key] = result.TryGetValue(key, out var current) ? current + 1 : 1;
            }

            return result;
        }

        private static WellFieldSummary Empty(string field, string source) =>
            new(
                field,
                source,
                0,
                new Dictionary<string, int>(),
                new Dictionary<string, int>(),
                new Dictionary<string, int>());
    }
}
