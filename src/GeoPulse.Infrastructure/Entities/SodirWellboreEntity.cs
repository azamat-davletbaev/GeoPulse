namespace GeoPulse.Infrastructure.Entities
{
    /// <summary>
    /// EF-сущность справочника ствола SODIR (таблица <c>sodir_wellbores</c>).
    /// Объединяет wellbore_development_all.csv и wellbore_exploration_all.csv;
    /// координаты хранятся в WGS84 (пересчитаны из ED50 на этапе импорта).
    /// </summary>
    public class SodirWellboreEntity
    {
        /// <summary>PK (identity).</summary>
        public int Id { get; set; }

        /// <summary>Код ствола НПД (уникальный, натуральный ключ).</summary>
        public int NpdWellBoreCode { get; set; }

        /// <summary>Полное имя ствола.</summary>
        public string WellboreName { get; set; } = string.Empty;

        /// <summary>Базовое имя ствола.</summary>
        public string WellName { get; set; } = string.Empty;

        /// <summary>Оператор бурения.</summary>
        public string Operator { get; set; } = string.Empty;

        /// <summary>Лицензия на добычу.</summary>
        public string? ProductionLicence { get; set; }

        /// <summary>Статус.</summary>
        public string? Status { get; set; }

        /// <summary>Назначение.</summary>
        public string? Purpose { get; set; }

        /// <summary>Содержимое (OIL/GAS/DRY/WATER...).</summary>
        public string? Content { get; set; }

        /// <summary>Тип по SODIR (DEVELOPMENT/EXPLORATION).</summary>
        public string? WellType { get; set; }

        /// <summary>Категория источника: development или exploration.</summary>
        public string Category { get; set; } = "development";

        /// <summary>Месторождение.</summary>
        public string? Field { get; set; }

        /// <summary>Открытие.</summary>
        public string? Discovery { get; set; }

        /// <summary>Дата входа в скважину.</summary>
        public DateOnly? EntryDate { get; set; }

        /// <summary>Дата окончания бурения.</summary>
        public DateOnly? CompletionDate { get; set; }

        /// <summary>Высота стола ротора, м.</summary>
        public double? KellyBushElevation { get; set; }

        /// <summary>Глубина воды, м.</summary>
        public double? WaterDepth { get; set; }

        /// <summary>Точка отхода, м.</summary>
        public double? KickOffPoint { get; set; }

        /// <summary>TVD — конечная вертикальная глубина, м.</summary>
        public double? FinalVerticalDepth { get; set; }

        /// <summary>MD — конечная глубина по стволу, м.</summary>
        public double? TotalDepth { get; set; }

        /// <summary>Исходный геодезический датум (ED50).</summary>
        public string? GeodeticDatum { get; set; }

        /// <summary>Широта WGS84, градусы.</summary>
        public double? Latitude { get; set; }

        /// <summary>Долгота WGS84, градусы.</summary>
        public double? Longitude { get; set; }

        /// <summary>Район.</summary>
        public string? MainArea { get; set; }

        /// <summary>Буровая установка.</summary>
        public string? DrillingFacility { get; set; }
    }
}
