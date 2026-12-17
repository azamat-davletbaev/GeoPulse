using System.Globalization;
using GeoPulse.Infrastructure;
using GeoPulse.Infrastructure.Entities;
using GeoPulse.Mcp.Ports;
using Microsoft.EntityFrameworkCore;

namespace GeoPulse.WebAPI.Mcp
{
    /// <summary>
    /// Read-only адаптер порта <see cref="ISodirWellboreReader"/>: ищет ствол в
    /// <c>sodir_wellbores</c> по нормализованному имени (<c>WellboreName</c>/<c>WellName</c>:
    /// точное совпадение, затем вхождение) или по коду НПД, и подтягивает до 15 горизонтов
    /// из <c>sodir_wellbore_formation_tops</c> по возрастанию <c>TopDepth</c>. Адаптер
    /// singleton, scoped <see cref="CoreDbContext"/> резолвится в собственном scope.
    /// </summary>
    public sealed class SodirWellboreReader : ISodirWellboreReader
    {
        private const int MaxFormationTops = 15;
        private const int MaxCandidates = 50;

        private readonly IServiceScopeFactory _scopeFactory;

        /// <summary>Конструктор.</summary>
        public SodirWellboreReader(IServiceScopeFactory scopeFactory)
        {
            _scopeFactory = scopeFactory;
        }

        /// <inheritdoc />
        public async Task<WellboreInfo?> GetWellboreInfoAsync(
            string wellboreQuery,
            CancellationToken cancellationToken = default)
        {
            var normalized = NormalizeQuery(wellboreQuery);
            if (normalized.Length == 0)
            {
                return null;
            }

            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();

            var wellbore = await FindWellboreAsync(db, normalized, cancellationToken).ConfigureAwait(false);
            if (wellbore is null)
            {
                return null;
            }

            var tops = await db.SodirWellboreFormationTops
                .AsNoTracking()
                .Where(top => top.NpdWellBoreCode == wellbore.NpdWellBoreCode)
                .OrderBy(top => top.TopDepth)
                .ThenBy(top => top.BottomDepth)
                .ThenBy(top => top.Name)
                .Take(MaxFormationTops)
                .Select(top => new { top.Name, top.Level, top.ParentName, top.TopDepth, top.BottomDepth })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            return new WellboreInfo(
                wellbore.NpdWellBoreCode,
                wellbore.WellboreName,
                wellbore.WellName,
                wellbore.Field,
                wellbore.Discovery,
                wellbore.ProductionLicence,
                wellbore.Operator,
                wellbore.Status,
                wellbore.Purpose,
                wellbore.Content,
                wellbore.WellType,
                wellbore.Category,
                wellbore.WaterDepth,
                wellbore.TotalDepth,
                wellbore.FinalVerticalDepth,
                wellbore.DrillingFacility,
                wellbore.EntryDate,
                wellbore.CompletionDate,
                tops.Select(top => new WellboreFormationTop(
                    top.Name,
                    top.Level,
                    top.ParentName,
                    top.TopDepth,
                    top.BottomDepth)).ToList());
        }

        private static async Task<SodirWellboreEntity?> FindWellboreAsync(
            CoreDbContext db,
            string normalized,
            CancellationToken cancellationToken)
        {
            // Числовой запрос — сначала код НПД (например, 5351), затем обычный поиск по имени.
            if (int.TryParse(normalized, NumberStyles.None, CultureInfo.InvariantCulture, out var code))
            {
                var byCode = await db.SodirWellbores
                    .AsNoTracking()
                    .FirstOrDefaultAsync(wellbore => wellbore.NpdWellBoreCode == code, cancellationToken)
                    .ConfigureAwait(false);
                if (byCode is not null)
                {
                    return byCode;
                }
            }

            var lowered = normalized.ToLowerInvariant();
            var candidates = await db.SodirWellbores
                .AsNoTracking()
                .Where(wellbore =>
                    wellbore.WellboreName.ToLower().Contains(lowered) ||
                    wellbore.WellName.ToLower().Contains(lowered))
                .OrderBy(wellbore => wellbore.NpdWellBoreCode)
                .Take(MaxCandidates)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            // Точное совпадение важнее вхождения: запрос «25/11-8» не должен уходить в «25/11-80»,
            // а точное имя ствола — в его ответвление с суффиксом («15/9-F-12» → «15/9-F-12 A»).
            return candidates
                .OrderBy(wellbore => MatchRank(wellbore.WellboreName, normalized))
                .ThenBy(wellbore => MatchRank(wellbore.WellName, normalized))
                .ThenBy(wellbore => wellbore.WellboreName.Length)
                .ThenBy(wellbore => wellbore.NpdWellBoreCode)
                .FirstOrDefault();
        }

        /// <summary>
        /// Ранг совпадения: 0 — точное имя, 1 — префикс с буквенным суффиксом-ответвлением,
        /// 2 — префикс с цифрой (другое имя), 3 — вхождение в середине имени.
        /// </summary>
        private static int MatchRank(string? candidate, string normalized)
        {
            var name = (candidate ?? string.Empty).Trim();
            if (string.Equals(name, normalized, StringComparison.OrdinalIgnoreCase))
            {
                return 0;
            }

            if (name.StartsWith(normalized, StringComparison.OrdinalIgnoreCase))
            {
                var rest = name[normalized.Length..].TrimStart();
                return rest.Length == 0 || !char.IsAsciiDigit(rest[0]) ? 1 : 2;
            }

            return name.Contains(normalized, StringComparison.OrdinalIgnoreCase) ? 3 : 4;
        }

        private static string NormalizeQuery(string? query)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                return string.Empty;
            }

            var parts = query.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            return string.Join(' ', parts).ToUpperInvariant();
        }
    }
}
