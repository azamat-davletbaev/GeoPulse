using GeoPulse.Core.Models;

namespace GeoPulse.Core.Repositories
{
    /// <summary>Read-only репозиторий справочника стволов SODIR (оператор/статус/категория).</summary>
    public interface ISodirWellboreRepository
    {
        /// <summary>Стволы SODIR по имени месторождения (регистр не важен); пусто — все стволы.</summary>
        /// <param name="fieldName">Имя месторождения; null/пусто — без фильтра.</param>
        /// <param name="cancellationToken">Токен отмены.</param>
        Task<IReadOnlyList<SodirWellbore>> GetByFieldAsync(
            string? fieldName,
            CancellationToken cancellationToken = default);
    }
}
