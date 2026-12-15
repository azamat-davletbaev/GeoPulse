namespace GeoPulse.Infrastructure.Entities
{
    /// <summary>
    /// EF-сущность справочника лицензии SODIR (таблица <c>sodir_licences</c>, licence.csv).
    /// Натуральный ключ — <c>prlNpdidLicence</c>.
    /// </summary>
    public class SodirLicenceEntity
    {
        /// <summary>PK (identity).</summary>
        public int Id { get; set; }

        /// <summary>Код лицензии НПД (уникальный).</summary>
        public int NpdidLicence { get; set; }

        /// <summary>Имя лицензии («001», «001 B»).</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>Имя лицензионной активности.</summary>
        public string? LicensingActivityName { get; set; }

        /// <summary>Основной район.</summary>
        public string? MainArea { get; set; }

        /// <summary>Статус.</summary>
        public string? Status { get; set; }

        /// <summary>Стратиграфия.</summary>
        public string? Stratigraphical { get; set; }

        /// <summary>Дата выдачи.</summary>
        public DateOnly? DateGranted { get; set; }

        /// <summary>Действует до.</summary>
        public DateOnly? DateValidTo { get; set; }

        /// <summary>Исходная площадь.</summary>
        public double? OriginalArea { get; set; }

        /// <summary>Текущая площадь.</summary>
        public double? CurrentArea { get; set; }

        /// <summary>Текущая фаза.</summary>
        public string? PhaseCurrent { get; set; }

        /// <summary>Разделён из лицензии.</summary>
        public string? PartitionFrom { get; set; }

        /// <summary>Код НПД лицензии-источника раздела.</summary>
        public int? NpdidPartitionFrom { get; set; }

        /// <summary>Дополнительная площадь к лицензии.</summary>
        public string? AdditAreaTo { get; set; }

        /// <summary>Код НПД лицензии доп. площади.</summary>
        public int? NpdidAdditAreaTo { get; set; }

        /// <summary>Ссылка на FactPages.</summary>
        public string? FactPageUrl { get; set; }

        /// <summary>Ссылка на FactMaps.</summary>
        public string? FactMapUrl { get; set; }

        /// <summary>Дата обновления.</summary>
        public DateOnly? DateUpdated { get; set; }

        /// <summary>Максимальная дата обновления.</summary>
        public DateOnly? DateUpdatedMax { get; set; }

        /// <summary>Дата синхронизации НПД.</summary>
        public DateOnly? DateSyncNpd { get; set; }

        /// <summary>Геометрия активной лицензии (GeoJSON WGS84, колонка jsonb) из map_licences.csv.</summary>
        public string? GeometryGeoJson { get; set; }
    }
}
