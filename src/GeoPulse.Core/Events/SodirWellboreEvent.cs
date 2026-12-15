namespace GeoPulse.Core.Events
{
    /// <summary>Событие справочника ствола SODIR (sodir.wellbore).</summary>
    public sealed record SodirWellboreEvent
    {
        public string EventType { get; init; } = EventTypes.SodirWellbore;

        public int SchemaVersion { get; init; } = EventTypes.SchemaVersion;

        public SodirWellboreData Data { get; init; } = new();
    }

    /// <summary>
    /// Данные события sodir.wellbore: справочник ствола из wellbore_development_all.csv
    /// или wellbore_exploration_all.csv. Координаты — уже пересчитанные в WGS84 (ED50 → WGS84).
    /// </summary>
    public sealed class SodirWellboreData
    {
        /// <summary>Код ствола НПД (wlbNpdidWellbore) — натуральный ключ.</summary>
        public int NpdidWellbore { get; set; }

        /// <summary>Полное имя ствола (wlbWellboreName).</summary>
        public string WellboreName { get; set; } = string.Empty;

        /// <summary>Базовое имя ствола (wlbWell).</summary>
        public string WellName { get; set; } = string.Empty;

        /// <summary>Оператор бурения (wlbDrillingOperator).</summary>
        public string Operator { get; set; } = string.Empty;

        /// <summary>Лицензия на добычу (wlbProductionLicence).</summary>
        public string? ProductionLicence { get; set; }

        /// <summary>Статус (wlbStatus).</summary>
        public string? Status { get; set; }

        /// <summary>Назначение (wlbPurpose).</summary>
        public string? Purpose { get; set; }

        /// <summary>Содержимое (wlbContent: OIL/GAS/DRY/WATER...).</summary>
        public string? Content { get; set; }

        /// <summary>Тип по SODIR (wlbWellType: DEVELOPMENT/EXPLORATION).</summary>
        public string? WellType { get; set; }

        /// <summary>Категория источника: development или exploration.</summary>
        public string Category { get; set; } = "development";

        /// <summary>Месторождение (wlbField).</summary>
        public string? Field { get; set; }

        /// <summary>Открытие (wlbDiscovery).</summary>
        public string? Discovery { get; set; }

        /// <summary>Дата входа в скважину (wlbEntryDate).</summary>
        public DateOnly? EntryDate { get; set; }

        /// <summary>Дата окончания бурения (wlbCompletionDate).</summary>
        public DateOnly? CompletionDate { get; set; }

        /// <summary>Высота стола ротора, м (wlbKellyBushElevation).</summary>
        public double? KellyBushElevation { get; set; }

        /// <summary>Глубина воды, м (wlbWaterDepth).</summary>
        public double? WaterDepth { get; set; }

        /// <summary>Точка отхода, м (wlbKickOffPoint).</summary>
        public double? KickOffPoint { get; set; }

        /// <summary>TVD — конечная вертикальная глубина, м (wlbFinalVerticalDepth).</summary>
        public double? FinalVerticalDepth { get; set; }

        /// <summary>MD — конечная глубина по стволу, м (wlbTotalDepth).</summary>
        public double? TotalDepth { get; set; }

        /// <summary>Исходный геодезический датум (wlbGeodeticDatum, как правило ED50).</summary>
        public string? GeodeticDatum { get; set; }

        /// <summary>Широта ED50 в десятичных градусах (wlbNsDecDeg) — сырое значение из CSV.</summary>
        public double? NsDecDeg { get; set; }

        /// <summary>Долгота ED50 в десятичных градусах (wlbEwDecDeg) — сырое значение из CSV.</summary>
        public double? EwDecDeg { get; set; }

        /// <summary>Широта WGS84 (пересчитана из wlbNsDecDeg / ED50).</summary>
        public double? Latitude { get; set; }

        /// <summary>Долгота WGS84 (пересчитана из wlbEwDecDeg / ED50).</summary>
        public double? Longitude { get; set; }

        /// <summary>Район (wlbMainArea).</summary>
        public string? MainArea { get; set; }

        /// <summary>Буровая установка (wlbDrillingFacility).</summary>
        public string? DrillingFacility { get; set; }
    }
}
