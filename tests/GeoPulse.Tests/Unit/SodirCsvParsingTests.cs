using System.Text;

namespace GeoPulse.Tests.Unit;

/// <summary>
/// Юнит-тесты CSV-парсера SODIR и маппинга колонок. Ключевой кейс — многострочные
/// значения в кавычках (field_description.csv): наивный Split(',') их ломает.
/// </summary>
public sealed class SodirCsvParsingTests
{
    private static CsvTable LoadFromString(string csv)
    {
        var path = Path.Combine(Path.GetTempPath(), $"sodir-{Guid.NewGuid():N}.csv");
        File.WriteAllText(path, csv, new UTF8Encoding(false));
        try
        {
            return CsvTable.Load(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void CsvReader_HandlesQuotedCommasAndEscapedQuotes()
    {
        var csv = "a,b\n1,\"x,y\"\n2,\"say \"\"hi\"\"\"\n";
        var rows = CsvReader.ReadRows(new StringReader(csv)).ToList();

        Assert.Equal(3, rows.Count);
        Assert.Equal("x,y", rows[1][1]);
        Assert.Equal("say \"hi\"", rows[2][1]);
    }

    [Fact]
    public void CsvReader_HandlesMultilineQuotedValue()
    {
        var csv = "h1,h2\n\"line1\nline2\",v\n";
        var rows = CsvReader.ReadRows(new StringReader(csv)).ToList();

        Assert.Equal(2, rows.Count);
        Assert.Equal("line1\nline2", rows[1][0]);
        Assert.Equal("v", rows[1][1]);
    }

    [Fact]
    public void ParseWellbores_MapsColumnsAndConvertsEd50ToWgs84()
    {
        var csv =
            "wlbNpdidWellbore,wlbWellboreName,wlbWell,wlbDrillingOperator,wlbNsDecDeg,wlbEwDecDeg," +
            "wlbGeodeticDatum,wlbTotalDepth,wlbFinalVerticalDepth,wlbField\n" +
            "6612,1/3-A-1 H,1/3-A-1,DONG E&P Norge AS,56.931961,2.671294,ED50,5927.0,3163.0,OSELVAR\n";

        var table = LoadFromString(csv);
        var wellbores = SodirParsers.ParseWellbores(table, "development").ToList();

        var wellbore = Assert.Single(wellbores);
        Assert.Equal(6612, wellbore.NpdidWellbore);
        Assert.Equal("1/3-A-1 H", wellbore.WellboreName);
        Assert.Equal("OSELVAR", wellbore.Field);
        Assert.Equal("development", wellbore.Category);
        Assert.Equal(5927.0, wellbore.TotalDepth);
        Assert.Equal(3163.0, wellbore.FinalVerticalDepth);
        Assert.Equal("ED50", wellbore.GeodeticDatum);

        // Сырые ED50-координаты из CSV пробрасываются на событие для консьюмера.
        Assert.Equal(56.931961, wellbore.NsDecDeg);
        Assert.Equal(2.671294, wellbore.EwDecDeg);

        // ED50 → WGS84: координата должна быть близкой, но не идентичной исходной.
        Assert.NotNull(wellbore.Latitude);
        Assert.NotNull(wellbore.Longitude);
        Assert.InRange(wellbore.Latitude!.Value, 56.0, 58.0);
        Assert.InRange(wellbore.Longitude!.Value, 2.0, 3.5);
        Assert.NotEqual(56.931961, wellbore.Latitude.Value);
    }

    [Fact]
    public void ParseFieldDescriptions_KeepsMultilineTextInSingleRow()
    {
        var csv =
            "fldName,fldDescriptionHeading,fldDescriptionText,fldNpdidField,fldDescriptionDateUpdated,DatesyncNPD\n" +
            "BALDER,Development,\"First line.\nSecond line, with comma.\",43562,20.02.2026,11.12.2026\n";

        var table = LoadFromString(csv);
        var descriptions = SodirParsers.ParseFieldDescriptions(table).ToList();

        var description = Assert.Single(descriptions);
        Assert.Equal("BALDER", description.FieldName);
        Assert.Equal("Development", description.Heading);
        Assert.Equal(43562, description.NpdidField);
        Assert.Contains("First line.", description.Text);
        Assert.Contains("Second line, with comma.", description.Text);
        Assert.Equal(new DateOnly(2026, 2, 20), description.DateUpdated);
    }

    [Fact]
    public void ParseFieldProductionMonthly_MapsUnitsColumns()
    {
        var csv =
            "prfInformationCarrier,prfYear,prfMonth,prfPrdOilNetMillSm3,prfPrdGasNetBillSm3," +
            "prfPrdNGLNetMillSm3,prfPrdCondensateNetMillSm3,prfPrdOeNetMillSm3," +
            "prfPrdProducedWaterInFieldMillSm3,prfNpdidInformationCarrier\n" +
            "ALBUSKJELL,1979,5,0.00417,0.00768,0.00033,0.00000,0.01218,0.00000,43437\n";

        var table = LoadFromString(csv);
        var monthly = SodirParsers.ParseFieldProductionMonthly(table).ToList();

        var row = Assert.Single(monthly);
        Assert.Equal(43437, row.NpdidInformationCarrier);
        Assert.Equal("ALBUSKJELL", row.CarrierName);
        Assert.Equal(1979, row.Year);
        Assert.Equal(5, row.Month);
        Assert.Equal(0.00417, row.OilNetMillSm3);
        Assert.Equal(0.00768, row.GasNetBillSm3);
        Assert.Equal(0.01218, row.OeNetMillSm3);
    }

    [Fact]
    public void ParseFields_MapsReferenceColumnsAndDates()
    {
        var csv =
            "fldName,cmpLongName,fldCurrentActivitySatus,wlbName,wlbCompletionDate,fldMainArea,fldHcType," +
            "fldNpdidOwner,fldNpdidField,wlbNpdidWellbore,cmpNpdidCompany,fldDateUpdated,DatesyncNPD\n" +
            "ALBUSKJELL,ConocoPhillips Skandinavia AS,Approved for production,1/6-1,26.11.1972,North sea," +
            "GAS/CONDENSATE,38724120,43437,239,2410696,07.05.2026,11.12.2026\n";

        var table = LoadFromString(csv);
        var fields = SodirParsers.ParseFields(table).ToList();

        var field = Assert.Single(fields);
        Assert.Equal(43437, field.NpdidField);
        Assert.Equal("ALBUSKJELL", field.FieldName);
        Assert.Equal("ConocoPhillips Skandinavia AS", field.CompanyLongName);
        Assert.Equal("Approved for production", field.CurrentActivityStatus);
        Assert.Equal("1/6-1", field.DiscoveryWellboreName);
        Assert.Equal(new DateOnly(1972, 11, 26), field.DiscoveryWellboreCompletionDate);
        Assert.Equal("North sea", field.MainArea);
        Assert.Equal("GAS/CONDENSATE", field.HcType);
        Assert.Equal(38724120, field.NpdidOwner);
        Assert.Equal(239, field.NpdidWellbore);
        Assert.Equal(2410696, field.NpdidCompany);
        Assert.Equal(new DateOnly(2026, 5, 7), field.DateUpdated);
        Assert.Null(field.OwnerKind);
    }

    [Fact]
    public void ParseLicences_MapsReferenceColumnsAndAreas()
    {
        var csv =
            "prlName,prlMainArea,prlStatus,prlStratigraphical,prlDateGranted,prlDateValidTo," +
            "prlOriginalArea,prlCurrentArea,prlPhaseCurrent,prlNpdidLicence,DatesyncNPD\n" +
            "001,North sea,ACTIVE,YES OR PARTLY,01.09.1965,01.03.2030,2146,101,PRODUCTION EXTENDED,20756,11.12.2026\n";

        var table = LoadFromString(csv);
        var licences = SodirParsers.ParseLicences(table).ToList();

        var licence = Assert.Single(licences);
        Assert.Equal(20756, licence.NpdidLicence);
        Assert.Equal("001", licence.Name);
        Assert.Equal("North sea", licence.MainArea);
        Assert.Equal("ACTIVE", licence.Status);
        Assert.Equal("YES OR PARTLY", licence.Stratigraphical);
        Assert.Equal(new DateOnly(1965, 9, 1), licence.DateGranted);
        Assert.Equal(new DateOnly(2030, 3, 1), licence.DateValidTo);
        Assert.Equal(2146, licence.OriginalArea);
        Assert.Equal(101, licence.CurrentArea);
        Assert.Equal("PRODUCTION EXTENDED", licence.PhaseCurrent);
        Assert.Null(licence.PartitionFrom);
    }

    [Fact]
    public void ParseWellboreFormationTops_RequiresCompositeKey()
    {
        var csv =
            "wlbName,lsuTopDepth,lsuBottomDepth,lsuName,lsuLevel,lsuNameParent,wlbNpdidWellbore," +
            "lsuNpdidLithoStrat,lsuNpdidLithoStratParent,IsuWellboreUpdatedDate,datesyncNPD\n" +
            "9/8-1,98,568,NORDLAND GP,GROUP,,145,113,,20.02.2026,11.12.2026\n" +
            "9/8-1,1597,1625,BLODØKS FM,FORMATION,SHETLAND GP,145,13,143,20.02.2026,11.12.2026\n" +
            "9/8-1,,,BROKEN FM,FORMATION,,145,9,,20.02.2026,11.12.2026\n";

        var table = LoadFromString(csv);
        var tops = SodirParsers.ParseWellboreFormationTops(table).ToList();

        // Строка без глубин отбрасывается: композитный ключ неполон.
        Assert.Equal(2, tops.Count);
        var first = tops[0];
        Assert.Equal(145, first.NpdWellBoreCode);
        Assert.Equal("NORDLAND GP", first.UnitName);
        Assert.Equal(98, first.TopDepth);
        Assert.Equal(568, first.BottomDepth);
        Assert.Equal("GROUP", first.UnitLevel);
        Assert.Null(first.ParentUnitName);
        Assert.Equal(new DateOnly(2026, 2, 20), first.WellboreUpdatedDate);
        Assert.Equal("SHETLAND GP", tops[1].ParentUnitName);
    }

    [Fact]
    public void ParseLicencePolygons_FiltersActiveAndMergesBlocks()
    {
        var csv =
            "prlNpdidLicence,prlName,prlStatus,prlAreaGeometryWKT\n" +
            "20756,001,ACTIVE,\"POLYGON ((2.45 59.16, 2.50 59.16, 2.50 59.20, 2.45 59.20, 2.45 59.16))\"\n" +
            "20757,091 F,INACTIVE,\"POLYGON ((2.45 59.16, 2.50 59.16, 2.50 59.20, 2.45 59.20, 2.45 59.16))\"\n" +
            "20756,001,ACTIVE,\"POLYGON ((3.00 60.00, 3.10 60.00, 3.10 60.10, 3.00 60.10, 3.00 60.00))\"\n";

        var table = LoadFromString(csv);
        var polygons = SodirParsers.ParseLicencePolygons(table).ToList();

        // INACTIVE-строка отброшена; два активных блока одной лицензии объединены.
        var licence = Assert.Single(polygons);
        Assert.Equal(20756, licence.NpdidLicence);
        Assert.Equal("001", licence.Name);
        Assert.Equal("ACTIVE", licence.Status);

        using var doc = System.Text.Json.JsonDocument.Parse(licence.GeometryGeoJson);
        Assert.Equal("MultiPolygon", doc.RootElement.GetProperty("type").GetString());
        Assert.Equal(2, doc.RootElement.GetProperty("coordinates").GetArrayLength());
    }

    [Fact]
    public void ParseLicencePolygons_SkipsInvalidWktAndReportsWarning()
    {
        var csv =
            "prlNpdidLicence,prlName,prlStatus,prlAreaGeometryWKT\n" +
            "20756,001,ACTIVE,\"POLYGON ((2.45 59.16, 2.50 59.16, 2.50 59.20, 2.45 59.20, 2.45 59.16))\"\n" +
            "20756,001,ACTIVE,\"POLYGON ((broken\"\n";

        var table = LoadFromString(csv);
        var warnings = new List<string>();
        var polygons = SodirParsers.ParseLicencePolygons(table, warnings.Add).ToList();

        var licence = Assert.Single(polygons);
        Assert.Single(warnings);
        using var doc = System.Text.Json.JsonDocument.Parse(licence.GeometryGeoJson);
        Assert.Equal("Polygon", doc.RootElement.GetProperty("type").GetString());
    }

    [Fact]
    public void ParseFieldPolygons_MapsMetadataAndGeometry()
    {
        var csv =
            "fldName,fldCurrentActivitySatus,fldNpdidField,fldAreaGeometryWKT\n" +
            "ALBUSKJELL,Producing,43437,\"MULTIPOLYGON (((2.90 56.65, 2.91 56.65, 2.91 56.66, 2.90 56.66, 2.90 56.65)), " +
            "((3.00 56.70, 3.01 56.70, 3.01 56.71, 3.00 56.71, 3.00 56.70)))\"\n";

        var table = LoadFromString(csv);
        var fields = SodirParsers.ParseFieldPolygons(table).ToList();

        var field = Assert.Single(fields);
        Assert.Equal(43437, field.NpdidField);
        Assert.Equal("ALBUSKJELL", field.FieldName);
        Assert.Equal("Producing", field.CurrentActivityStatus);

        using var doc = System.Text.Json.JsonDocument.Parse(field.GeometryGeoJson);
        Assert.Equal("MultiPolygon", doc.RootElement.GetProperty("type").GetString());
        Assert.Equal(2, doc.RootElement.GetProperty("coordinates").GetArrayLength());
    }
}
