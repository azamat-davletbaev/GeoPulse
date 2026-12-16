using GeoPulse.Core.Models;
using GeoPulse.Core.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GeoPulse.Infrastructure.Repositories
{
    /// <summary>Репозиторий справочника стволов SODIR (EF Core, read-only, AsNoTracking).</summary>
    public sealed class SodirWellboreRepository : ISodirWellboreRepository
    {
        private readonly CoreDbContext _db;

        /// <summary>Конструктор.</summary>
        public SodirWellboreRepository(CoreDbContext db)
        {
            _db = db;
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<SodirWellbore>> GetByFieldAsync(
            string? fieldName,
            CancellationToken cancellationToken = default)
        {
            var query = _db.SodirWellbores.AsNoTracking();

            if (!string.IsNullOrWhiteSpace(fieldName))
            {
                var lowered = fieldName.Trim().ToLowerInvariant();
                query = query.Where(wellbore => wellbore.Field != null && wellbore.Field.ToLower() == lowered);
            }

            var entities = await query
                .OrderBy(wellbore => wellbore.NpdWellBoreCode)
                .ToListAsync(cancellationToken);

            return entities.Select(wellbore => new SodirWellbore
            {
                NpdWellBoreCode = wellbore.NpdWellBoreCode,
                WellboreName = wellbore.WellboreName,
                WellName = wellbore.WellName,
                Operator = wellbore.Operator,
                Status = wellbore.Status,
                Purpose = wellbore.Purpose,
                Content = wellbore.Content,
                WellType = wellbore.WellType,
                Category = wellbore.Category,
                Field = wellbore.Field
            }).ToList();
        }
    }
}
