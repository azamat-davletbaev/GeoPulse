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
}
