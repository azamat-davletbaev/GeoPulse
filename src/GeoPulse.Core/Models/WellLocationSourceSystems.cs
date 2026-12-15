namespace GeoPulse.Core.Models
{
    /// <summary>Значения колонки <c>well_locations.source_system</c> — контур-источник координат устья.</summary>
    public static class WellLocationSourceSystems
    {
        /// <summary>Скважины Volve (координаты устьев из сида и траекторий).</summary>
        public const string Volve = "volve";

        /// <summary>Стволы SODIR (координаты устьев из wellbore_*.csv, ED50 → WGS84).</summary>
        public const string Sodir = "sodir";
    }
}
