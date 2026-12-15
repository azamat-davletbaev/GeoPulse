namespace GeoPulse.Core.Models
{
    /// <summary>Устье ствола SODIR (строка <c>well_locations</c> с <c>source_system = 'sodir'</c>) для карты.</summary>
    public sealed class SodirWellboreLocation
    {
        /// <summary>Код ствола НПД (external_id) в виде строки.</summary>
        public string NpdidWellbore { get; init; } = string.Empty;

        /// <summary>Имя ствола (wlbWellboreName).</summary>
        public string? WellboreName { get; init; }

        /// <summary>Месторождение, если известно.</summary>
        public string? FieldName { get; init; }

        /// <summary>Назначение/тип ствола.</summary>
        public string? Purpose { get; init; }

        /// <summary>Широта WGS84, градусы.</summary>
        public double Latitude { get; init; }

        /// <summary>Долгота WGS84, градусы.</summary>
        public double Longitude { get; init; }
    }
}
