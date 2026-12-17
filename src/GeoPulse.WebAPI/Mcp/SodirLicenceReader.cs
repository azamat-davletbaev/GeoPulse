using System.Globalization;
using GeoPulse.Infrastructure;
using GeoPulse.Infrastructure.Entities;
using GeoPulse.Mcp.Ports;
using Microsoft.EntityFrameworkCore;

namespace GeoPulse.WebAPI.Mcp
{
    /// <summary>
    /// Read-only адаптер порта <see cref="ISodirLicenceReader"/>: ищет лицензию в
    /// <c>sodir_licences</c> по нормализованному имени (префикс «PL» и регистр не важны,
    /// ведущие нули номера допускаются: «001» = «1») или по коду <c>NpdidLicence</c>, затем
    /// собирает связанные стволы <c>sodir_wellbores</c> по <c>ProductionLicence</c>
    /// (оператор, месторождения, открытия, число стволов и выборка имён). Адаптер singleton,
    /// scoped <see cref="CoreDbContext"/> резолвится в собственном scope.
    /// </summary>
    public sealed class SodirLicenceReader : ISodirLicenceReader
    {
        private const int MaxSampleWellbores = 10;

        private readonly IServiceScopeFactory _scopeFactory;

        /// <summary>Конструктор.</summary>
        public SodirLicenceReader(IServiceScopeFactory scopeFactory)
        {
            _scopeFactory = scopeFactory;
        }

        /// <inheritdoc />
        public async Task<LicenceInfo?> GetLicenceInfoAsync(
            string licenceQuery,
            CancellationToken cancellationToken = default)
        {
            var normalized = NormalizeLicenceName(licenceQuery);
            if (normalized.Length == 0)
            {
                return null;
            }

            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();

            var licence = await FindLicenceAsync(db, normalized, cancellationToken).ConfigureAwait(false);
            if (licence is null)
            {
                return null;
            }

            // Ключ связи — имя лицензии как оно хранится в справочнике (обе таблицы приходят из
            // CSV SODIR, поэтому формат имени совпадает: «001», «1174 S»).
            var licenceKey = licence.Name.Trim().ToLowerInvariant();
            var wellbores = await db.SodirWellbores
                .AsNoTracking()
                .Where(wellbore =>
                    wellbore.ProductionLicence != null &&
                    wellbore.ProductionLicence.ToLower() == licenceKey)
                .Select(wellbore => new
                {
                    wellbore.WellboreName,
                    wellbore.Field,
                    wellbore.Discovery,
                    wellbore.Operator
                })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            return new LicenceInfo(
                licence.NpdidLicence,
                licence.Name,
                licence.LicensingActivityName,
                licence.MainArea,
                licence.Status,
                licence.Stratigraphical,
                licence.DateGranted,
                licence.DateValidTo,
                licence.OriginalArea,
                licence.CurrentArea,
                licence.PhaseCurrent,
                licence.PartitionFrom,
                MostFrequent(wellbores.Select(wellbore => wellbore.Operator)),
                wellbores.Count,
                DistinctSorted(wellbores.Select(wellbore => wellbore.Field)),
                DistinctSorted(wellbores.Select(wellbore => wellbore.Discovery)),
                wellbores
                    .Select(wellbore => wellbore.WellboreName?.Trim())
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .Select(name => name!)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(name => name, StringComparer.Ordinal)
                    .Take(MaxSampleWellbores)
                    .ToList());
        }

        private static async Task<SodirLicenceEntity?> FindLicenceAsync(
            CoreDbContext db,
            string normalized,
            CancellationToken cancellationToken)
        {
            var lowered = normalized.ToLowerInvariant();
            var padded = ZeroPadVariant(lowered);

            var query = db.SodirLicences.AsNoTracking();
            query = padded is null
                ? query.Where(licence => licence.Name.ToLower() == lowered)
                : query.Where(licence => licence.Name.ToLower() == lowered || licence.Name.ToLower() == padded);

            var candidates = await query
                .Take(5)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var byName = candidates
                .OrderBy(licence => string.Equals(
                    NormalizeLicenceName(licence.Name), normalized, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(licence => licence.Name.Length)
                .ThenBy(licence => licence.NpdidLicence)
                .FirstOrDefault();
            if (byName is not null)
            {
                return byName;
            }

            // Числовой запрос без совпадения по имени — код лицензии НПД (prlNpdidLicence).
            if (int.TryParse(normalized, NumberStyles.None, CultureInfo.InvariantCulture, out var npdidLicence))
            {
                return await db.SodirLicences
                    .AsNoTracking()
                    .FirstOrDefaultAsync(licence => licence.NpdidLicence == npdidLicence, cancellationToken)
                    .ConfigureAwait(false);
            }

            return null;
        }

        /// <summary>
        /// Нормализует имя лицензии: регистр, пробелы, префикс «PL»/«PL.»/«LICENCE», суффикс без
        /// пробела («1174S» → «1174 S») и ведущие нули номера («001» → «1»).
        /// </summary>
        private static string NormalizeLicenceName(string? query)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                return string.Empty;
            }

            var parts = query.Trim().Trim('«', '»', '"', '\'').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var text = string.Join(' ', parts).ToUpperInvariant();

            while (text.Length > 0)
            {
                if (text.StartsWith("PRODUCTION LICENCE", StringComparison.Ordinal) ||
                    text.StartsWith("PRODUCTION LICENSE", StringComparison.Ordinal))
                {
                    text = text["PRODUCTION LICENCE".Length..].TrimStart();
                }
                else if (text.StartsWith("LICENCE ", StringComparison.Ordinal) ||
                         text.StartsWith("LICENSE ", StringComparison.Ordinal))
                {
                    text = text[8..].TrimStart();
                }
                else if (text.StartsWith("PL", StringComparison.Ordinal) &&
                         (text.Length == 2 || !char.IsAsciiLetter(text[2])))
                {
                    text = text[2..].TrimStart();
                    if (text.StartsWith('.'))
                    {
                        text = text[1..].TrimStart();
                    }
                }
                else
                {
                    break;
                }
            }

            if (text.Length == 0)
            {
                return string.Empty;
            }

            // «1174S» → «1174 S»: отделяем буквенный суффикс от номера.
            var split = 0;
            while (split < text.Length && char.IsAsciiDigit(text[split]))
            {
                split++;
            }

            if (split > 0 && split < text.Length && char.IsAsciiLetter(text[split]))
            {
                text = string.Concat(text.AsSpan(0, split), " ", text.AsSpan(split));
            }

            // Ведущие нули номера лицензии не значимы: «001» = «1», «065» = «65».
            var zeroCount = 0;
            while (zeroCount < text.Length && text[zeroCount] == '0')
            {
                zeroCount++;
            }

            if (zeroCount > 0 && zeroCount < text.Length && char.IsAsciiDigit(text[zeroCount]))
            {
                text = text[zeroCount..];
            }

            return text;
        }

        /// <summary>Вариант имени с ведущими нулями до трёх цифр: «7» → «007», «1 b» → «001 b».</summary>
        private static string? ZeroPadVariant(string lowered)
        {
            var space = lowered.IndexOf(' ');
            var head = space < 0 ? lowered : lowered[..space];
            var tail = space < 0 ? string.Empty : lowered[space..];
            if (head.Length is 0 or >= 3 || !head.All(char.IsAsciiDigit))
            {
                return null;
            }

            var padded = head.PadLeft(3, '0') + tail;
            return padded == lowered ? null : padded;
        }

        private static IReadOnlyList<string> DistinctSorted(IEnumerable<string?> values) =>
            values
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value!.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToList();

        private static string? MostFrequent(IEnumerable<string?> values) =>
            values
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value!.Trim())
                .GroupBy(value => value, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(group => group.Count())
                .ThenBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => group.Key)
                .FirstOrDefault();
    }
}
