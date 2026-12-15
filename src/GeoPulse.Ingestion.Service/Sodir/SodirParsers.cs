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

        /// <summary>Парсит field.csv (справочник месторождения).</summary>
        public static IEnumerable<SodirFieldData> ParseFields(CsvTable table)
        {
            foreach (var row in table.Rows)
            {
                var fieldId = CsvValue.ToInt(table.Get(row, "fldNpdidField"));
                if (fieldId is null)
                {
                    continue;
                }

                yield return new SodirFieldData
                {
                    NpdidField = fieldId.Value,
                    FieldName = CsvValue.ToText(table.Get(row, "fldName")) ?? string.Empty,
                    CompanyLongName = CsvValue.ToText(table.Get(row, "cmpLongName")),
                    CurrentActivityStatus = CsvValue.ToText(table.Get(row, "fldCurrentActivitySatus")),
                    DiscoveryWellboreName = CsvValue.ToText(table.Get(row, "wlbName")),
                    DiscoveryWellboreCompletionDate = CsvValue.ToDate(table.Get(row, "wlbCompletionDate")),
                    MainArea = CsvValue.ToText(table.Get(row, "fldMainArea")),
                    OwnerKind = CsvValue.ToText(table.Get(row, "fldOwnerKind")),
                    OwnerName = CsvValue.ToText(table.Get(row, "fldOwnerName")),
                    MainSupplyBase = CsvValue.ToText(table.Get(row, "fldMainSupplyBase")),
                    HcType = CsvValue.ToText(table.Get(row, "fldHcType")),
                    NpdidOwner = CsvValue.ToInt(table.Get(row, "fldNpdidOwner")),
                    NpdidWellbore = CsvValue.ToInt(table.Get(row, "wlbNpdidWellbore")),
                    NpdidCompany = CsvValue.ToInt(table.Get(row, "cmpNpdidCompany")),
                    FactPageUrl = CsvValue.ToText(table.Get(row, "fldFactPageUrl")),
                    FactMapUrl = CsvValue.ToText(table.Get(row, "fldFactMapUrl")),
                    DateUpdated = CsvValue.ToDate(table.Get(row, "fldDateUpdated")),
                    DateUpdatedMax = CsvValue.ToDate(table.Get(row, "fldDateUpdatedMax")),
                    DateSyncNpd = CsvValue.ToDate(table.Get(row, "DatesyncNPD"))
                };
            }
        }

        /// <summary>Парсит licence.csv (справочник лицензии).</summary>
        public static IEnumerable<SodirLicenceData> ParseLicences(CsvTable table)
        {
            foreach (var row in table.Rows)
            {
                var licenceId = CsvValue.ToInt(table.Get(row, "prlNpdidLicence"));
                if (licenceId is null)
                {
                    continue;
                }

                yield return new SodirLicenceData
                {
                    NpdidLicence = licenceId.Value,
                    Name = CsvValue.ToText(table.Get(row, "prlName")) ?? string.Empty,
                    LicensingActivityName = CsvValue.ToText(table.Get(row, "prlLicensingActivityName")),
                    MainArea = CsvValue.ToText(table.Get(row, "prlMainArea")),
                    Status = CsvValue.ToText(table.Get(row, "prlStatus")),
                    Stratigraphical = CsvValue.ToText(table.Get(row, "prlStratigraphical")),
                    DateGranted = CsvValue.ToDate(table.Get(row, "prlDateGranted")),
                    DateValidTo = CsvValue.ToDate(table.Get(row, "prlDateValidTo")),
                    OriginalArea = CsvValue.ToDouble(table.Get(row, "prlOriginalArea")),
                    CurrentArea = CsvValue.ToDouble(table.Get(row, "prlCurrentArea")),
                    PhaseCurrent = CsvValue.ToText(table.Get(row, "prlPhaseCurrent")),
                    PartitionFrom = CsvValue.ToText(table.Get(row, "prlPartitionFrom")),
                    NpdidPartitionFrom = CsvValue.ToInt(table.Get(row, "prlNPDIDPartitionFrom")),
                    AdditAreaTo = CsvValue.ToText(table.Get(row, "prlAdditAreaTo")),
                    NpdidAdditAreaTo = CsvValue.ToInt(table.Get(row, "prlNPDIDAdditAreaTo")),
                    FactPageUrl = CsvValue.ToText(table.Get(row, "prlFactPageUrl")),
                    FactMapUrl = CsvValue.ToText(table.Get(row, "prlFactMapUrl")),
                    DateUpdated = CsvValue.ToDate(table.Get(row, "prlDateUpdated")),
                    DateUpdatedMax = CsvValue.ToDate(table.Get(row, "prlDateUpdatedMax")),
                    DateSyncNpd = CsvValue.ToDate(table.Get(row, "DatesyncNPD"))
                };
            }
        }

        /// <summary>
        /// Парсит wellbore_formation_top.csv. Требует непустые глубины и имя единицы:
        /// без полного композитного ключа строка не идемпотентна при upsert.
        /// </summary>
        public static IEnumerable<SodirWellboreFormationTopData> ParseWellboreFormationTops(CsvTable table)
        {
            foreach (var row in table.Rows)
            {
                var wellboreId = CsvValue.ToInt(table.Get(row, "wlbNpdidWellbore"));
                var top = CsvValue.ToDouble(table.Get(row, "lsuTopDepth"));
                var bottom = CsvValue.ToDouble(table.Get(row, "lsuBottomDepth"));
                var unitName = CsvValue.ToText(table.Get(row, "lsuName"));
                if (wellboreId is null || top is null || bottom is null || string.IsNullOrWhiteSpace(unitName))
                {
                    continue;
                }

                yield return new SodirWellboreFormationTopData
                {
                    NpdWellBoreCode = wellboreId.Value,
                    WellboreName = CsvValue.ToText(table.Get(row, "wlbName")) ?? string.Empty,
                    TopDepth = top.Value,
                    BottomDepth = bottom.Value,
                    UnitName = unitName,
                    UnitLevel = CsvValue.ToText(table.Get(row, "lsuLevel")),
                    ParentUnitName = CsvValue.ToText(table.Get(row, "lsuNameParent")),
                    NpdidLithoStrat = CsvValue.ToInt(table.Get(row, "lsuNpdidLithoStrat")),
                    NpdidLithoStratParent = CsvValue.ToInt(table.Get(row, "lsuNpdidLithoStratParent")),
                    WellboreUpdatedDate = CsvValue.ToDate(table.Get(row, "IsuWellboreUpdatedDate")),
                    DateSyncNpd = CsvValue.ToDate(table.Get(row, "datesyncNPD"))
                };
            }
        }
    }
}
