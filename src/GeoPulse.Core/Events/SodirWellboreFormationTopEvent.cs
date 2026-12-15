namespace GeoPulse.Core.Events
{
    /// <summary>Событие литостратиграфического горизонта ствола SODIR (sodir.wellbore.formation.top).</summary>
    public sealed record SodirWellboreFormationTopEvent
    {
        public string EventType { get; init; } = EventTypes.SodirWellboreFormationTop;

        public int SchemaVersion { get; init; } = EventTypes.SchemaVersion;

        public SodirWellboreFormationTopData Data { get; init; } = new();
    }

    /// <summary>
    /// Данные события sodir.wellbore.formation.top (wellbore_formation_top.csv): вскрытый
    /// стволом пласт/группа с интервалом глубин. Натуральный ключ — композит
    /// (NpdWellBoreCode, TopDepth, BottomDepth, UnitName).
    /// </summary>
    public sealed class SodirWellboreFormationTopData
    {
        /// <summary>Код ствола НПД (wlbNpdidWellbore) — часть натурального ключа.</summary>
        public int NpdWellBoreCode { get; set; }

        /// <summary>Имя ствола (wlbName).</summary>
        public string WellboreName { get; set; } = string.Empty;

        /// <summary>Глубина кровли, м (lsuTopDepth) — часть натурального ключа.</summary>
        public double TopDepth { get; set; }

        /// <summary>Глубина подошвы, м (lsuBottomDepth) — часть натурального ключа.</summary>
        public double BottomDepth { get; set; }

        /// <summary>Имя литостратиграфической единицы (lsuName) — часть натурального ключа.</summary>
        public string UnitName { get; set; } = string.Empty;

        /// <summary>Уровень единицы (lsuLevel: GROUP / FORMATION).</summary>
        public string? UnitLevel { get; set; }

        /// <summary>Имя родительской единицы (lsuNameParent).</summary>
        public string? ParentUnitName { get; set; }

        /// <summary>Код литостратиграфической единицы НПД (lsuNpdidLithoStrat).</summary>
        public int? NpdidLithoStrat { get; set; }

        /// <summary>Код НПД родительской единицы (lsuNpdidLithoStratParent).</summary>
        public int? NpdidLithoStratParent { get; set; }

        /// <summary>Дата обновления ствола (IsuWellboreUpdatedDate — опечатка «Isu» в источнике).</summary>
        public DateOnly? WellboreUpdatedDate { get; set; }

        /// <summary>Дата синхронизации НПД (datesyncNPD — строчная «d» в источнике).</summary>
        public DateOnly? DateSyncNpd { get; set; }
    }
}
