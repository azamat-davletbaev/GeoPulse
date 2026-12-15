namespace GeoPulse.Core.Events
{
    /// <summary>Событие справочника месторождения SODIR (sodir.field).</summary>
    public sealed record SodirFieldEvent
    {
        public string EventType { get; init; } = EventTypes.SodirField;

        public int SchemaVersion { get; init; } = EventTypes.SchemaVersion;

        public SodirFieldData Data { get; init; } = new();
    }

    /// <summary>
    /// Данные события sodir.field (field.csv). Координаты и карты не хранятся —
    /// сохраняются только URL-ссылки на FactPages/FactMaps SODIR.
    /// </summary>
    public sealed class SodirFieldData
    {
        /// <summary>Код месторождения НПД (fldNpdidField) — натуральный ключ.</summary>
        public int NpdidField { get; set; }

        /// <summary>Имя месторождения (fldName).</summary>
        public string FieldName { get; set; } = string.Empty;

        /// <summary>Полное имя компании-оператора (cmpLongName).</summary>
        public string? CompanyLongName { get; set; }

        /// <summary>Текущий статус активности (fldCurrentActivitySatus — опечатка «Satus» в источнике).</summary>
        public string? CurrentActivityStatus { get; set; }

        /// <summary>Имя ствола открытия (wlbName).</summary>
        public string? DiscoveryWellboreName { get; set; }

        /// <summary>Дата окончания бурения ствола открытия (wlbCompletionDate).</summary>
        public DateOnly? DiscoveryWellboreCompletionDate { get; set; }

        /// <summary>Основной район (fldMainArea: North sea / Norwegian sea).</summary>
        public string? MainArea { get; set; }

        /// <summary>Тип владельца (fldOwnerKind).</summary>
        public string? OwnerKind { get; set; }

        /// <summary>Имя владельца (fldOwnerName).</summary>
        public string? OwnerName { get; set; }

        /// <summary>Основная база снабжения (fldMainSupplyBase).</summary>
        public string? MainSupplyBase { get; set; }

        /// <summary>Тип углеводородов (fldHcType: OIL/GAS, GAS/CONDENSATE).</summary>
        public string? HcType { get; set; }

        /// <summary>Код владельца НПД (fldNpdidOwner).</summary>
        public int? NpdidOwner { get; set; }

        /// <summary>Код ствола НПД ствола открытия (wlbNpdidWellbore).</summary>
        public int? NpdidWellbore { get; set; }

        /// <summary>Код компании НПД (cmpNpdidCompany).</summary>
        public int? NpdidCompany { get; set; }

        /// <summary>Ссылка на FactPages (fldFactPageUrl).</summary>
        public string? FactPageUrl { get; set; }

        /// <summary>Ссылка на FactMaps (fldFactMapUrl).</summary>
        public string? FactMapUrl { get; set; }

        /// <summary>Дата обновления (fldDateUpdated).</summary>
        public DateOnly? DateUpdated { get; set; }

        /// <summary>Максимальная дата обновления (fldDateUpdatedMax).</summary>
        public DateOnly? DateUpdatedMax { get; set; }

        /// <summary>Дата синхронизации НПД (DatesyncNPD).</summary>
        public DateOnly? DateSyncNpd { get; set; }
    }
}
