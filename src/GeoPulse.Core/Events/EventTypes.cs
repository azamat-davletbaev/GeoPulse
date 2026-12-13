namespace GeoPulse.Core.Events
{
    /// <summary>Допустимые типы событий и версия схемы.</summary>
    public static class EventTypes
    {
        /// <summary>Регистрация скважины.</summary>
        public const string WellRegistered = "well.registered";

        /// <summary>Суточная добыча.</summary>
        public const string ProductionDaily = "production.daily";

        /// <summary>Траектория ствола (well.trajectory).</summary>
        public const string Trajectory = "well.trajectory";

        /// <summary>Справочник ствола SODIR (sodir.wellbore): development и exploration в одном типе.</summary>
        public const string SodirWellbore = "sodir.wellbore";

        /// <summary>Помесячная добыча по information carrier SODIR (sodir.field.production.monthly).</summary>
        public const string SodirFieldProductionMonthly = "sodir.field.production.monthly";

        /// <summary>Описание месторождения SODIR для RAG (sodir.field.description).</summary>
        public const string SodirFieldDescription = "sodir.field.description";

        /// <summary>Текущая версия схемы событий.</summary>
        public const int SchemaVersion = 1;
    }
}
