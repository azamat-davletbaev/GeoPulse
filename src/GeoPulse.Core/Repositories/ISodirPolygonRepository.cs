using GeoPulse.Core.Models;

namespace GeoPulse.Core.Repositories
{
    /// <summary>Read-only репозиторий полигонов SODIR (лицензии и месторождения) для карты.</summary>
    public interface ISodirPolygonRepository
    {
        /// <summary>Лицензии с непустой геометрией (GeoJSON WGS84).</summary>
        Task<IReadOnlyList<SodirLicenceGeometry>> GetLicencePolygonsAsync(CancellationToken cancellationToken = default);

        /// <summary>Месторождения с непустой геометрией (GeoJSON WGS84).</summary>
        Task<IReadOnlyList<SodirFieldGeometry>> GetFieldPolygonsAsync(CancellationToken cancellationToken = default);
    }
}