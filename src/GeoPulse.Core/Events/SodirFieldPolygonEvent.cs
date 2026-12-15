namespace GeoPulse.Core.Events
{
    /// <summary>Событие геометрии месторождения SODIR (sodir.field.polygon, map_fields.csv).</summary>
    public sealed record SodirFieldPolygonEvent
    {
        public string EventType { get; init; } = EventTypes.SodirFieldPolygon;

        public int SchemaVersion { get; init; } = EventTypes.SchemaVersion;

        public SodirFieldPolygonData Data { get; init; } = new();
    }

    /// <summary>
    /// Данные события sodir.field.polygon: контур месторождения уже в GeoJSON WGS84.
    /// Табличные поля месторождения приходят отдельным событием sodir.field и при upsert
    /// не перезатираются.
    /// </summary>
    public sealed class SodirFieldPolygonData
    {
        /// <summary>Код месторождения НПД (fldNpdidField) — натуральный ключ.</summary>
        public int NpdidField { get; set; }

        /// <summary>Имя месторождения (fldName) — для попапа и NOT NULL-колонки field_name.</summary>
        public string FieldName { get; set; } = string.Empty;

        /// <summary>Статус активности (fldCurrentActivitySatus — опечатка в источнике).</summary>
        public string? CurrentActivityStatus { get; set; }

        /// <summary>Геометрия в формате GeoJSON (WGS84): Polygon или MultiPolygon.</summary>
        public string GeometryGeoJson { get; set; } = string.Empty;
    }
}