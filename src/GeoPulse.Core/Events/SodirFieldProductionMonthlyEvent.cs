namespace GeoPulse.Core.Events
{
    /// <summary>Событие помесячной добычи по information carrier SODIR (sodir.field.production.monthly).</summary>
    public sealed record SodirFieldProductionMonthlyEvent
    {
        public string EventType { get; init; } = EventTypes.SodirFieldProductionMonthly;

        public int SchemaVersion { get; init; } = EventTypes.SchemaVersion;

        public SodirFieldProductionMonthlyData Data { get; init; } = new();
    }

    /// <summary>
    /// Данные события sodir.field.production.monthly (field_production_monthly.csv).
    /// Единицы: нефть/NGL/конденсат/OE/вода — млн Sm³, газ — млрд Sm³.
    /// </summary>
    public sealed class SodirFieldProductionMonthlyData
    {
        /// <summary>Код носителя информации НПД (prfNpdidInformationCarrier) — натуральный ключ.</summary>
        public int NpdidInformationCarrier { get; set; }

        /// <summary>Имя носителя: месторождение или открытие (prfInformationCarrier).</summary>
        public string CarrierName { get; set; } = string.Empty;

        /// <summary>Год (prfYear).</summary>
        public int Year { get; set; }

        /// <summary>Месяц (prfMonth), 1..12.</summary>
        public int Month { get; set; }

        /// <summary>Нефть, млн Sm³ (prfPrdOilNetMillSm3).</summary>
        public double? OilNetMillSm3 { get; set; }

        /// <summary>Газ, млрд Sm³ (prfPrdGasNetBillSm3).</summary>
        public double? GasNetBillSm3 { get; set; }

        /// <summary>NGL, млн Sm³ (prfPrdNGLNetMillSm3).</summary>
        public double? NglNetMillSm3 { get; set; }

        /// <summary>Конденсат, млн Sm³ (prfPrdCondensateNetMillSm3).</summary>
        public double? CondensateNetMillSm3 { get; set; }

        /// <summary>Нефтяной эквивалент, млн Sm³ (prfPrdOeNetMillSm3).</summary>
        public double? OeNetMillSm3 { get; set; }

        /// <summary>Попутная вода, млн Sm³ (prfPrdProducedWaterInFieldMillSm3).</summary>
        public double? ProducedWaterMillSm3 { get; set; }
    }
}
