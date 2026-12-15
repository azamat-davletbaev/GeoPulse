using GeoPulse.Core.Models;
using GeoPulse.Core.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GeoPulse.Infrastructure.Repositories
{
    /// <summary>Репозиторий устьев стволов SODIR (EF Core, read-only, AsNoTracking).</summary>
    public sealed class SodirWellboreLocationRepository : ISodirWellboreLocationRepository
    {
        private readonly CoreDbContext _db;

        /// <summary>Конструктор.</summary>
        public SodirWellboreLocationRepository(CoreDbContext db)
        {
            _db = db;
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<SodirWellboreLocation>> GetWellboresAsync(
            string? fieldName,
            CancellationToken cancellationToken = default)
        {
            var query = _db.WellLocations
                .AsNoTracking()
                .Where(location => location.SourceSystem == WellLocationSourceSystems.Sodir);

            if (!string.IsNullOrWhiteSpace(fieldName))
            {
                var trimmed = fieldName.Trim();
                query = query.Where(location => location.FieldName == trimmed);
            }

            var entities = await query
                .OrderBy(location => location.ExternalId)
                .ToListAsync(cancellationToken);

            return entities.Select(location => new SodirWellboreLocation
            {
                NpdidWellbore = location.ExternalId ?? string.Empty,
                WellboreName = location.WellName,
                FieldName = location.FieldName,
                Purpose = location.WellPurpose,
                Latitude = location.Latitude,
                Longitude = location.Longitude
            }).ToList();
        }
    }
}
