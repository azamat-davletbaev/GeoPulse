namespace GeoPulse.Infrastructure.Entities
{
    /// <summary>
    /// EF-сущность справочника месторождения SODIR (таблица <c>sodir_fields</c>, field.csv).
    /// Натуральный ключ — <c>fldNpdidField</c>.
    /// </summary>
    public class SodirFieldEntity
    {
        /// <summary>PK (identity).</summary>
        public int Id { get; set; }

        /// <summary>Код месторождения НПД (уникальный).</summary>
        public int NpdidField { get; set; }

        /// <summary>Имя месторождения.</summary>
        public string FieldName { get; set; } = string.Empty;

        /// <summary>Полное имя компании-оператора.</summary>
        public string? CompanyLongName { get; set; }

        /// <summary>Текущий статус активности.</summary>
        public string? CurrentActivityStatus { get; set; }

        /// <summary>Имя ствола открытия.</summary>
        public string? DiscoveryWellboreName { get; set; }

        /// <summary>Дата окончания бурения ствола открытия.</summary>
        public DateOnly? DiscoveryWellboreCompletionDate { get; set; }

        /// <summary>Основной район.</summary>
        public string? MainArea { get; set; }

        /// <summary>Тип владельца.</summary>
        public string? OwnerKind { get; set; }

        /// <summary>Имя владельца.</summary>
        public string? OwnerName { get; set; }

        /// <summary>Основная база снабжения.</summary>
        public string? MainSupplyBase { get; set; }

        /// <summary>Тип углеводородов.</summary>
        public string? HcType { get; set; }

        /// <summary>Код владельца НПД.</summary>
        public int? NpdidOwner { get; set; }

        /// <summary>Код ствола НПД ствола открытия.</summary>
        public int? NpdidWellbore { get; set; }

        /// <summary>Код компании НПД.</summary>
        public int? NpdidCompany { get; set; }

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

        /// <summary>Контур месторождения (GeoJSON WGS84, колонка jsonb) из map_fields.csv.</summary>
        public string? GeometryGeoJson { get; set; }
    }
}
