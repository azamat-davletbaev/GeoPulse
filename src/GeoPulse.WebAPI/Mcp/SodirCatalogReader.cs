using GeoPulse.Infrastructure;
using GeoPulse.Mcp.Ports;
using Microsoft.EntityFrameworkCore;

namespace GeoPulse.WebAPI.Mcp
{
    /// <summary>
    /// Read-only адаптер порта <see cref="ISodirCatalogReader"/>: агрегаты по
    /// <c>sodir_fields</c> и <c>sodir_licences</c> (+ операторы из связанных
    /// <c>sodir_wellbores</c>). Singleton, scoped <see cref="CoreDbContext"/> резолвится
    /// в собственном scope.
    /// </summary>
    public sealed class SodirCatalogReader : ISodirCatalogReader
    {
        private const int MaxTopFields = 15;
        private const int MaxLicences = 15;
        private const int MaxTopOperators = 10;

        private readonly IServiceScopeFactory _scopeFactory;

        /// <summary>Конструктор.</summary>
        public SodirCatalogReader(IServiceScopeFactory scopeFactory)
        {
            _scopeFactory = scopeFactory;
        }

        /// <inheritdoc />
        public async Task<SodirFieldsSummary> GetFieldsSummaryAsync(
            CancellationToken cancellationToken = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();

            var fields = await db.SodirFields
                .AsNoTracking()
                .Select(field => new
                {
                    field.NpdidField,
                    field.FieldName,
                    field.MainArea,
                    field.CurrentActivityStatus,
                    field.CompanyLongName,
                    field.HcType
                })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var producing = fields.Count(field => IsProducing(field.CurrentActivityStatus));
            var shutIn = fields.Count(field => IsShutIn(field.CurrentActivityStatus));

            var byMainArea = fields
                .GroupBy(field => NormalizeMainArea(field.MainArea), StringComparer.OrdinalIgnoreCase)
                .Select(group => new { Area = group.Key, Count = group.Count() })
                .OrderByDescending(item => item.Count)
                .ThenBy(item => item.Area, StringComparer.Ordinal)
                .ToDictionary(item => item.Area, item => item.Count, StringComparer.OrdinalIgnoreCase);

            // «Top fields» — сначала действующие (Producing), затем по имени; список ограничен 15.
            var topFields = fields
                .OrderByDescending(field => IsProducing(field.CurrentActivityStatus))
                .ThenBy(field => field.FieldName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(field => field.NpdidField)
                .Take(MaxTopFields)
                .Select(field => new SodirFieldSummaryItem(
                    field.NpdidField,
                    field.FieldName,
                    NormalizeMainArea(field.MainArea),
                    field.CurrentActivityStatus,
                    field.CompanyLongName,
                    field.HcType))
                .ToList();

            return new SodirFieldsSummary(
                fields.Count,
                byMainArea,
                producing,
                shutIn,
                Math.Max(0, fields.Count - producing - shutIn),
                topFields);
        }

        /// <inheritdoc />
        public async Task<SodirLicencesSummary> GetLicencesSummaryAsync(
            CancellationToken cancellationToken = default)
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();

            var licences = await db.SodirLicences
                .AsNoTracking()
                .Select(licence => new
                {
                    licence.NpdidLicence,
                    licence.Name,
                    licence.Status,
                    licence.MainArea,
                    licence.PhaseCurrent
                })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            // Оператор лицензии в sodir_licences не хранится: это самый частый оператор
            // связанных стволов sodir_wellbores по ProductionLicence (как в SodirLicenceReader).
            var wellbores = await db.SodirWellbores
                .AsNoTracking()
                .Where(wellbore => wellbore.ProductionLicence != null)
                .Select(wellbore => new { wellbore.ProductionLicence, wellbore.Operator })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var operatorsByLicence = wellbores
                .Where(wellbore => !string.IsNullOrWhiteSpace(wellbore.Operator))
                .GroupBy(
                    wellbore => NormalizeLicenceKey(wellbore.ProductionLicence),
                    StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    group => group.Key,
                    group => group
                        .GroupBy(wellbore => wellbore.Operator.Trim(), StringComparer.OrdinalIgnoreCase)
                        .OrderByDescending(operatorGroup => operatorGroup.Count())
                        .ThenBy(operatorGroup => operatorGroup.Key, StringComparer.Ordinal)
                        .Select(operatorGroup => operatorGroup.Key)
                        .First(),
                    StringComparer.OrdinalIgnoreCase);

            var items = licences
                .Select(licence => new SodirLicenceSummaryItem(
                    licence.NpdidLicence,
                    licence.Name,
                    licence.Status,
                    NormalizeMainArea(licence.MainArea),
                    licence.PhaseCurrent,
                    operatorsByLicence.TryGetValue(NormalizeLicenceKey(licence.Name), out var licenceOperator)
                        ? licenceOperator
                        : null))
                .ToList();

            var activeCount = items.Count(item => IsActive(item.Status));

            var byMainArea = items
                .GroupBy(item => item.MainArea ?? "Unknown", StringComparer.OrdinalIgnoreCase)
                .Select(group => new { Area = group.Key, Count = group.Count() })
                .OrderByDescending(item => item.Count)
                .ThenBy(item => item.Area, StringComparer.Ordinal)
                .ToDictionary(item => item.Area, item => item.Count, StringComparer.OrdinalIgnoreCase);

            var topOperators = TopOperators(items);
            var topActiveOperators = TopOperators(items.Where(item => IsActive(item.Status)));

            // Компактный список: сначала активные лицензии, затем по имени.
            var licenceList = items
                .OrderByDescending(item => IsActive(item.Status))
                .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.NpdidLicence)
                .Take(MaxLicences)
                .ToList();

            return new SodirLicencesSummary(
                items.Count,
                activeCount,
                items.Count - activeCount,
                byMainArea,
                topOperators,
                topActiveOperators,
                licenceList);
        }

        private static IReadOnlyList<SodirLicenceOperatorCount> TopOperators(
            IEnumerable<SodirLicenceSummaryItem> items) =>
            items
                .Where(item => !string.IsNullOrWhiteSpace(item.Operator))
                .GroupBy(item => item.Operator!, StringComparer.OrdinalIgnoreCase)
                .Select(group => new SodirLicenceOperatorCount(group.Key, group.Count()))
                .OrderByDescending(item => item.LicenceCount)
                .ThenBy(item => item.Operator, StringComparer.Ordinal)
                .Take(MaxTopOperators)
                .ToList();

        private static bool IsActive(string? status) =>
            string.Equals(status?.Trim(), "ACTIVE", StringComparison.OrdinalIgnoreCase);

        private static bool IsProducing(string? status) =>
            (status ?? string.Empty).Contains("producing", StringComparison.OrdinalIgnoreCase);

        private static bool IsShutIn(string? status)
        {
            var text = (status ?? string.Empty).Trim();
            return text.Contains("shut", StringComparison.OrdinalIgnoreCase) ||
                   text.Contains("closed", StringComparison.OrdinalIgnoreCase) ||
                   text.Equals("ceased", StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeMainArea(string? value)
        {
            var text = (value ?? string.Empty).Trim();
            if (text.Length == 0)
            {
                return "Unknown";
            }

            return text.ToLowerInvariant() switch
            {
                "north sea" or "northsea" => "North Sea",
                "norwegian sea" or "norwegiansea" => "Norwegian Sea",
                "barents sea" or "barentssea" => "Barents Sea",
                _ => text
            };
        }

        private static string NormalizeLicenceKey(string? value) =>
            (value ?? string.Empty).Trim().ToLowerInvariant();
    }
}
