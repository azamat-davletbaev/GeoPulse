using GeoPulse.Core.Models;
using GeoPulse.Core.Repositories;
using Microsoft.EntityFrameworkCore;

namespace GeoPulse.Infrastructure.Repositories
{
    /// <summary>Репозиторий полигонов SODIR (EF Core, read-only, AsNoTracking).</summary>
    public sealed class SodirPolygonRepository : ISodirPolygonRepository
    {
        private readonly CoreDbContext _db;

        /// <summary>Конструктор.</summary>
        public SodirPolygonRepository(CoreDbContext db)
        {
            _db = db;
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<SodirLicenceGeometry>> GetLicencePolygonsAsync(
            CancellationToken cancellationToken = default)
        {
            var entities = await _db.SodirLicences
                .AsNoTracking()
                .Where(licence => licence.GeometryGeoJson != null)
                .OrderBy(licence => licence.NpdidLicence)
                .ToListAsync(cancellationToken);

            return entities.Select(licence => new SodirLicenceGeometry
            {
                NpdidLicence = licence.NpdidLicence,
                Name = licence.Name,
                Status = licence.Status,
                MainArea = licence.MainArea,
                PhaseCurrent = licence.PhaseCurrent,
                FactMapUrl = licence.FactMapUrl,
                GeometryGeoJson = licence.GeometryGeoJson!
            }).ToList();
        }

        /// <inheritdoc />
        public async Task<IReadOnlyList<SodirFieldGeometry>> GetFieldPolygonsAsync(
            CancellationToken cancellationToken = default)
        {
            var entities = await _db.SodirFields
                .AsNoTracking()
                .Where(field => field.GeometryGeoJson != null)
                .OrderBy(field => field.NpdidField)
                .ToListAsync(cancellationToken);

            return entities.Select(field => new SodirFieldGeometry
            {
                NpdidField = field.NpdidField,
                FieldName = field.FieldName,
                CurrentActivityStatus = field.CurrentActivityStatus,
                MainArea = field.MainArea,
                HcType = field.HcType,
                FactMapUrl = field.FactMapUrl,
                GeometryGeoJson = field.GeometryGeoJson!
            }).ToList();
        }
    }
}