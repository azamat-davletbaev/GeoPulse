namespace GeoPulse.Core.Events
{
    /// <summary>Событие геометрии лицензии SODIR (sodir.licence.polygon, map_licences.csv).</summary>
    public sealed record SodirLicencePolygonEvent
    {
        public string EventType { get; init; } = EventTypes.SodirLicencePolygon;

        public int SchemaVersion { get; init; } = EventTypes.SchemaVersion;

        public SodirLicencePolygonData Data { get; init; } = new();
    }

    /// <summary>
    /// Данные события sodir.licence.polygon: геометрия активной лицензии (или объединённая
    /// из нескольких активных блоков) уже в GeoJSON WGS84. Табличные поля лицензии приходят
    /// отдельным событием sodir.licence и при upsert не перезатираются.
    /// </summary>
    public sealed class SodirLicencePolygonData
    {
        /// <summary>Код лицензии НПД (prlNpdidLicence) — натуральный ключ.</summary>
        public int NpdidLicence { get; set; }

        /// <summary>Имя лицензии (prlName) — для попапа и NOT NULL-колонки name.</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>Статус лицензии (prlStatus: ACTIVE).</summary>
        public string? Status { get; set; }

        /// <summary>Геометрия в формате GeoJSON (WGS84): Polygon или MultiPolygon.</summary>
        public string GeometryGeoJson { get; set; } = string.Empty;
    }
}