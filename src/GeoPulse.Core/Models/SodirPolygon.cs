namespace GeoPulse.Core.Models
{
    /// <summary>Геометрия лицензии SODIR для карты (GeoJSON WGS84 + метаданные попапа).</summary>
    public sealed class SodirLicenceGeometry
    {
        /// <summary>Код лицензии НПД.</summary>
        public int NpdidLicence { get; init; }

        /// <summary>Имя лицензии.</summary>
        public string Name { get; init; } = string.Empty;

        /// <summary>Статус лицензии.</summary>
        public string? Status { get; init; }

        /// <summary>Основной район.</summary>
        public string? MainArea { get; init; }

        /// <summary>Текущая фаза.</summary>
        public string? PhaseCurrent { get; init; }

        /// <summary>Ссылка на FactMaps.</summary>
        public string? FactMapUrl { get; init; }

        /// <summary>Геометрия GeoJSON (WGS84): Polygon или MultiPolygon.</summary>
        public string GeometryGeoJson { get; init; } = string.Empty;
    }

    /// <summary>Геометрия месторождения SODIR для карты (GeoJSON WGS84 + метаданные попапа).</summary>
    public sealed class SodirFieldGeometry
    {
        /// <summary>Код месторождения НПД.</summary>
        public int NpdidField { get; init; }

        /// <summary>Имя месторождения.</summary>
        public string FieldName { get; init; } = string.Empty;

        /// <summary>Статус активности.</summary>
        public string? CurrentActivityStatus { get; init; }

        /// <summary>Основной район.</summary>
        public string? MainArea { get; init; }

        /// <summary>Тип углеводородов.</summary>
        public string? HcType { get; init; }

        /// <summary>Ссылка на FactMaps.</summary>
        public string? FactMapUrl { get; init; }

        /// <summary>Геометрия GeoJSON (WGS84): Polygon или MultiPolygon.</summary>
        public string GeometryGeoJson { get; init; } = string.Empty;
    }
}