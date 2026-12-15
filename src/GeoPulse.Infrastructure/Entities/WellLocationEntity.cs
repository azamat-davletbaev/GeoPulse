using GeoPulse.Core.Models;

namespace GeoPulse.Infrastructure.Entities
{
    /// <summary>
    /// EF-сущность координат устья (таблица <c>well_locations</c>). Объединяет контуры
    /// Volve (<c>source_system = 'volve'</c>, <c>well_id</c> заполнен) и SODIR
    /// (<c>source_system = 'sodir'</c>, <c>external_id = npdidWellbore</c>, <c>well_id = null</c>).
    /// </summary>
    public class WellLocationEntity
    {
        /// <summary>PK (identity).</summary>
        public int Id { get; set; }

        /// <summary>FK → wells.Id (только для Volve; для SODIR — null).</summary>
        public int? WellId { get; set; }

        /// <summary>Контур-источник координат: volve или sodir.</summary>
        public string SourceSystem { get; set; } = WellLocationSourceSystems.Volve;

        /// <summary>Внешний идентификатор ствола (для SODIR — npdidWellbore строкой).</summary>
        public string? ExternalId { get; set; }

        /// <summary>Имя ствола (для SODIR — wlbWellboreName).</summary>
        public string? WellName { get; set; }

        /// <summary>Месторождение, если известно.</summary>
        public string? FieldName { get; set; }

        /// <summary>Назначение/тип ствола (wlbPurpose, при null — wlbWellType).</summary>
        public string? WellPurpose { get; set; }

        /// <summary>Широта WGS84, градусы.</summary>
        public double Latitude { get; set; }

        /// <summary>Долгота WGS84, градусы.</summary>
        public double Longitude { get; set; }

        /// <summary>Источник координат (файл WITSML и преобразование).</summary>
        public string Source { get; set; } = string.Empty;

        /// <summary>Скважина (навигация; только для Volve).</summary>
        public WellEntity? Well { get; set; }
    }
}
