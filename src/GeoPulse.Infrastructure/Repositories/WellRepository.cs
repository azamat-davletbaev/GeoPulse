using GeoPulse.Core.Models;
using GeoPulse.Core.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GeoPulse.Infrastructure.Repositories
{
    /// <summary>Репозиторий скважин (EF Core).</summary>
    public sealed class WellRepository : IWellRepository
    {
        private readonly CoreDbContext _db;

        /// <summary>Конструктор.</summary>
        public WellRepository(CoreDbContext db)
        {
            _db = db;
        }

        /// <inheritdoc />
        public async Task<Well?> GetByIdAsync(int id, CancellationToken cancellationToken = default)
        {
            var entity = await _db.Wells
                .AsNoTracking()
                .FirstOrDefaultAsync(well => well.Id == id, cancellationToken);

            return entity is null ? null : Mapper.ToModel(entity);
        }

        /// <inheritdoc />
        public async Task<Well?> GetByNpdWellBoreCodeAsync(int npdWellBoreCode, CancellationToken cancellationToken = default)
        {
            var entity = await _db.Wells
                .AsNoTracking()
                .FirstOrDefaultAsync(well => well.NpdWellBoreCode == npdWellBoreCode, cancellationToken);

            return entity is null ? null : Mapper.ToModel(entity);
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<Well>> GetAllAsync(CancellationToken cancellationToken = default)
        {
            var entities = await _db.Wells
                .AsNoTracking()
                .OrderBy(well => well.NpdWellBoreCode)
                .ToListAsync(cancellationToken);

            return entities.Select(Mapper.ToModel).ToList();
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<WellLocation>> GetAllWithLocationsAsync(CancellationToken cancellationToken = default)
        {
            var entities = await _db.Wells
                .AsNoTracking()
                .Include(well => well.WellLocation)
                .Include(well => well.WellTrajectoryMeta)
                // Изоляция Volve: в well_locations теперь лежат и строки SODIR (well_id = null);
                // берём только устья контура Volve, чтобы не задвоить скважины.
                .Where(well => well.WellLocation == null
                    || well.WellLocation.SourceSystem == WellLocationSourceSystems.Volve)
                .OrderBy(well => well.NpdWellBoreCode)
                .ToListAsync(cancellationToken);

            return entities.Select(Mapper.ToWellLocation).ToList();
        }
    }
}
