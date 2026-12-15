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

        /// <summary>Справочник месторождения SODIR (sodir.field): field.csv.</summary>
        public const string SodirField = "sodir.field";

        /// <summary>Справочник лицензии SODIR (sodir.licence): licence.csv.</summary>
        public const string SodirLicence = "sodir.licence";

        /// <summary>Литостратиграфический вскрытый горизонт ствола SODIR (sodir.wellbore.formation.top).</summary>
        public const string SodirWellboreFormationTop = "sodir.wellbore.formation.top";

        /// <summary>Фрагмент (чанк) текстового отчёта Volve для RAG (report.document).</summary>
        public const string ReportDocument = "report.document";

        /// <summary>Текущая версия схемы событий.</summary>
        public const int SchemaVersion = 1;
    }
}
