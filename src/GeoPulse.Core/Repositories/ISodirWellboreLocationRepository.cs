using GeoPulse.Core.Models;

namespace GeoPulse.Core.Repositories
{
    /// <summary>Read-only репозиторий устьев стволов SODIR для карты.</summary>
    public interface ISodirWellboreLocationRepository
    {
        /// <summary>Устья стволов SODIR (source_system = 'sodir'), опционально по месторождению.</summary>
        /// <param name="fieldName">Фильтр по имени месторождения; null/пусто — без фильтра.</param>
        /// <param name="cancellationToken">Токен отмены.</param>
        Task<IReadOnlyList<SodirWellboreLocation>> GetWellboresAsync(
            string? fieldName,
            CancellationToken cancellationToken = default);
    }
}
