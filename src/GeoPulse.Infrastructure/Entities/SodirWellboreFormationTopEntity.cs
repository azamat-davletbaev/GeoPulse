namespace GeoPulse.Infrastructure.Entities
{
    /// <summary>
    /// EF-сущность литостратиграфического горизонта ствола SODIR (таблица
    /// <c>sodir_wellbore_formation_tops</c>, wellbore_formation_top.csv). Натуральный ключ —
    /// композит (npd_well_bore_code, top_depth, bottom_depth, name).
    /// </summary>
    public class SodirWellboreFormationTopEntity
    {
        /// <summary>PK (identity).</summary>
        public int Id { get; set; }

        /// <summary>Код ствола НПД (часть натурального ключа).</summary>
        public int NpdWellBoreCode { get; set; }

        /// <summary>Имя ствола.</summary>
        public string WellboreName { get; set; } = string.Empty;

        /// <summary>Глубина кровли, м (часть натурального ключа).</summary>
        public double TopDepth { get; set; }

        /// <summary>Глубина подошвы, м (часть натурального ключа).</summary>
        public double BottomDepth { get; set; }

        /// <summary>Имя литостратиграфической единицы (колонка name, часть натурального ключа).</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>Уровень единицы (GROUP / FORMATION).</summary>
        public string? Level { get; set; }

        /// <summary>Имя родительской единицы.</summary>
        public string? ParentName { get; set; }

        /// <summary>Код литостратиграфической единицы НПД.</summary>
        public int? NpdidLithoStrat { get; set; }

        /// <summary>Код НПД родительской единицы.</summary>
        public int? NpdidLithoStratParent { get; set; }

        /// <summary>Дата обновления ствола.</summary>
        public DateOnly? WellboreUpdatedDate { get; set; }

        /// <summary>Дата синхронизации НПД.</summary>
        public DateOnly? DateSyncNpd { get; set; }
    }
}
