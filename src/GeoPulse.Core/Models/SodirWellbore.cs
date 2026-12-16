namespace GeoPulse.Core.Models
{
    /// <summary>
    /// Справочные данные ствола SODIR (таблица <c>sodir_wellbores</c>): оператор, статус,
    /// категория (development/exploration), назначение и тип. Read-only проекция для MCP-инструментов
    /// и агрегатов по месторождению (в отличие от <see cref="SodirWellboreLocation"/>, где только устье).
    /// </summary>
    public sealed class SodirWellbore
    {
        /// <summary>Код ствола НПД (натуральный ключ).</summary>
        public int NpdWellBoreCode { get; init; }

        /// <summary>Полное имя ствола.</summary>
        public string WellboreName { get; init; } = string.Empty;

        /// <summary>Базовое имя ствола.</summary>
        public string WellName { get; init; } = string.Empty;

        /// <summary>Оператор бурения.</summary>
        public string Operator { get; init; } = string.Empty;

        /// <summary>Статус ствола.</summary>
        public string? Status { get; init; }

        /// <summary>Назначение (PRODUCTION/INJECTION/...).</summary>
        public string? Purpose { get; init; }

        /// <summary>Содержимое (OIL/GAS/DRY/WATER...).</summary>
        public string? Content { get; init; }

        /// <summary>Тип по SODIR (DEVELOPMENT/EXPLORATION).</summary>
        public string? WellType { get; init; }

        /// <summary>Категория источника: development или exploration.</summary>
        public string Category { get; init; } = "development";

        /// <summary>Месторождение.</summary>
        public string? Field { get; init; }
    }
}
