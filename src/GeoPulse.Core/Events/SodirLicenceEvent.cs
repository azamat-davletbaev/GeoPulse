namespace GeoPulse.Core.Events
{
    /// <summary>Событие справочника лицензии SODIR (sodir.licence).</summary>
    public sealed record SodirLicenceEvent
    {
        public string EventType { get; init; } = EventTypes.SodirLicence;

        public int SchemaVersion { get; init; } = EventTypes.SchemaVersion;

        public SodirLicenceData Data { get; init; } = new();
    }

    /// <summary>
    /// Данные события sodir.licence (licence.csv): лицензия на добычу с площадями
    /// (original/current area) и статусом.
    /// </summary>
    public sealed class SodirLicenceData
    {
        /// <summary>Код лицензии НПД (prlNpdidLicence) — натуральный ключ.</summary>
        public int NpdidLicence { get; set; }

        /// <summary>Имя лицензии (prlName: «001», «001 B», «001 CS»).</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>Имя лицензионной активности (prlLicensingActivityName).</summary>
        public string? LicensingActivityName { get; set; }

        /// <summary>Основной район (prlMainArea).</summary>
        public string? MainArea { get; set; }

        /// <summary>Статус (prlStatus: ACTIVE).</summary>
        public string? Status { get; set; }

        /// <summary>Стратиграфия (prlStratigraphical: YES OR PARTLY / NO).</summary>
        public string? Stratigraphical { get; set; }

        /// <summary>Дата выдачи (prlDateGranted).</summary>
        public DateOnly? DateGranted { get; set; }

        /// <summary>Действует до (prlDateValidTo).</summary>
        public DateOnly? DateValidTo { get; set; }

        /// <summary>Исходная площадь (prlOriginalArea).</summary>
        public double? OriginalArea { get; set; }

        /// <summary>Текущая площадь (prlCurrentArea).</summary>
        public double? CurrentArea { get; set; }

        /// <summary>Текущая фаза (prlPhaseCurrent).</summary>
        public string? PhaseCurrent { get; set; }

        /// <summary>Разделён из лицензии (prlPartitionFrom).</summary>
        public string? PartitionFrom { get; set; }

        /// <summary>Код НПД лицензии-источника раздела (prlNPDIDPartitionFrom).</summary>
        public int? NpdidPartitionFrom { get; set; }

        /// <summary>Дополнительная площадь к лицензии (prlAdditAreaTo).</summary>
        public string? AdditAreaTo { get; set; }

        /// <summary>Код НПД лицензии доп. площади (prlNPDIDAdditAreaTo).</summary>
        public int? NpdidAdditAreaTo { get; set; }

        /// <summary>Ссылка на FactPages (prlFactPageUrl).</summary>
        public string? FactPageUrl { get; set; }

        /// <summary>Ссылка на FactMaps (prlFactMapUrl).</summary>
        public string? FactMapUrl { get; set; }

        /// <summary>Дата обновления (prlDateUpdated).</summary>
        public DateOnly? DateUpdated { get; set; }

        /// <summary>Максимальная дата обновления (prlDateUpdatedMax).</summary>
        public DateOnly? DateUpdatedMax { get; set; }

        /// <summary>Дата синхронизации НПД (DatesyncNPD).</summary>
        public DateOnly? DateSyncNpd { get; set; }
    }
}
