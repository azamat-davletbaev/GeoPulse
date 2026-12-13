using GeoPulse.Core.Events;
using GeoPulse.Core.Geometry;

namespace GeoPulse.Ingestion.Service.Sodir
{
    /// <summary>Разбор CSV SODIR в события (маппинг колонок — из фактических заголовков файлов).</summary>
    public static class SodirParsers
    {
        /// <summary>Парсит wellbore_development_all.csv / wellbore_exploration_all.csv.</summary>
        /// <param name="table">Загруженная таблица.</param>
        /// <param name="category">development или exploration.</param>
        public static IEnumerable<SodirWellboreData> ParseWellbores(CsvTable table, string category)
        {
            foreach (var row in table.Rows)
            {
                var npdid = CsvValue.ToInt(table.Get(row, "wlbNpdidWellbore"));
                if (npdid is null)
                {
                    continue;
                }

                var latitude = CsvValue.ToDouble(table.Get(row, "wlbNsDecDeg"));
                var longitude = CsvValue.ToDouble(table.Get(row, "wlbEwDecDeg"));

                double? wgsLat = null;
                double? wgsLon = null;
                if (latitude.HasValue && longitude.HasValue)
                {
                    var (lat, lon) = CoordinateTransform.Ed50DegreesToWgs84(latitude.Value, longitude.Value);
                    wgsLat = lat;
                    wgsLon = lon;
                }

                yield return new SodirWellboreData
                {
                    NpdidWellbore = npdid.Value,
                    WellboreName = CsvValue.ToText(table.Get(row, "wlbWellboreName")) ?? string.Empty,
                    WellName = CsvValue.ToText(table.Get(row, "wlbWell")) ?? string.Empty,
                    Operator = CsvValue.ToText(table.Get(row, "wlbDrillingOperator")) ?? string.Empty,
                    ProductionLicence = CsvValue.ToText(table.Get(row, "wlbProductionLicence")),
                    Status = CsvValue.ToText(table.Get(row, "wlbStatus")),
                    Purpose = CsvValue.ToText(table.Get(row, "wlbPurpose")),
                    Content = CsvValue.ToText(table.Get(row, "wlbContent")),
                    WellType = CsvValue.ToText(table.Get(row, "wlbWellType")),
                    Category = category,
                    Field = CsvValue.ToText(table.Get(row, "wlbField")),
                    Discovery = CsvValue.ToText(table.Get(row, "wlbDiscovery")),
                    EntryDate = CsvValue.ToDate(table.Get(row, "wlbEntryDate")),
                    CompletionDate = CsvValue.ToDate(table.Get(row, "wlbCompletionDate")),
                    KellyBushElevation = CsvValue.ToDouble(table.Get(row, "wlbKellyBushElevation")),
                    WaterDepth = CsvValue.ToDouble(table.Get(row, "wlbWaterDepth")),
                    KickOffPoint = CsvValue.ToDouble(table.Get(row, "wlbKickOffPoint")),
                    FinalVerticalDepth = CsvValue.ToDouble(table.Get(row, "wlbFinalVerticalDepth")),
                    TotalDepth = CsvValue.ToDouble(table.Get(row, "wlbTotalDepth")),
                    GeodeticDatum = CsvValue.ToText(table.Get(row, "wlbGeodeticDatum")),
                    Latitude = wgsLat,
                    Longitude = wgsLon,
                    MainArea = CsvValue.ToText(table.Get(row, "wlbMainArea")),
                    DrillingFacility = CsvValue.ToText(table.Get(row, "wlbDrillingFacility"))
                };
            }
        }

        /// <summary>Парсит field_production_monthly.csv.</summary>
        public static IEnumerable<SodirFieldProductionMonthlyData> ParseFieldProductionMonthly(CsvTable table)
        {
            foreach (var row in table.Rows)
            {
                var carrierId = CsvValue.ToInt(table.Get(row, "prfNpdidInformationCarrier"));
                var year = CsvValue.ToInt(table.Get(row, "prfYear"));
                var month = CsvValue.ToInt(table.Get(row, "prfMonth"));
                if (carrierId is null || year is null || month is null || month < 1 || month > 12)
                {
                    continue;
                }

                yield return new SodirFieldProductionMonthlyData
                {
                    NpdidInformationCarrier = carrierId.Value,
                    CarrierName = CsvValue.ToText(table.Get(row, "prfInformationCarrier")) ?? string.Empty,
                    Year = year.Value,
                    Month = month.Value,
                    OilNetMillSm3 = CsvValue.ToDouble(table.Get(row, "prfPrdOilNetMillSm3")),
                    GasNetBillSm3 = CsvValue.ToDouble(table.Get(row, "prfPrdGasNetBillSm3")),
                    NglNetMillSm3 = CsvValue.ToDouble(table.Get(row, "prfPrdNGLNetMillSm3")),
                    CondensateNetMillSm3 = CsvValue.ToDouble(table.Get(row, "prfPrdCondensateNetMillSm3")),
                    OeNetMillSm3 = CsvValue.ToDouble(table.Get(row, "prfPrdOeNetMillSm3")),
                    ProducedWaterMillSm3 = CsvValue.ToDouble(table.Get(row, "prfPrdProducedWaterInFieldMillSm3"))
                };
            }
        }

        /// <summary>Парсит field_description.csv.</summary>
        public static IEnumerable<SodirFieldDescriptionData> ParseFieldDescriptions(CsvTable table)
        {
            foreach (var row in table.Rows)
            {
                var fieldId = CsvValue.ToInt(table.Get(row, "fldNpdidField"));
                var text = CsvValue.ToText(table.Get(row, "fldDescriptionText"));
                if (fieldId is null || string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }

                yield return new SodirFieldDescriptionData
                {
                    FieldName = CsvValue.ToText(table.Get(row, "fldName")) ?? string.Empty,
                    Heading = CsvValue.ToText(table.Get(row, "fldDescriptionHeading")) ?? string.Empty,
                    Text = text,
                    NpdidField = fieldId.Value,
                    DateUpdated = CsvValue.ToDate(table.Get(row, "fldDescriptionDateUpdated"))
                };
            }
        }
    }
}
