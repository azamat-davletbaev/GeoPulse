using System.ComponentModel;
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
