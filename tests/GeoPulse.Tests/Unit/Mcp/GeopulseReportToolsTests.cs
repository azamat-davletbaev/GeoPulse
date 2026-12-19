namespace GeoPulse.Tests.Unit.Mcp;

/// <summary>Юнит-тесты инструмента generate_production_report: валидация scope/format и URL API.</summary>
public sealed class GeopulseReportToolsTests
{
    [Fact]
    public async Task Generate_FieldXlsx_ReturnsMonthlyXlsxUrlAndSheets()
    {
        var tool = new GeopulseReportTools();

        var report = await tool.GenerateProductionReportAsync("field", format: "xlsx");

        Assert.Equal("field", report.Scope);
        Assert.Null(report.NpdWellBoreCode);
        Assert.Equal("xlsx", report.Format);
        Assert.Equal("/api/Reports/monthly.xlsx", report.Url);
        Assert.Equal("Скачать Excel (.xlsx)", report.Label);
        Assert.Equal(new[] { "Сводка", "Помесячно", "По скважинам" }, report.Sheets);
        Assert.Contains("Volve", report.Summary);
    }

    [Fact]
    public async Task Generate_FieldCsv_ReturnsMonthlyCsvUrl()
    {
        var tool = new GeopulseReportTools();

        var report = await tool.GenerateProductionReportAsync("field", format: "csv");

        Assert.Equal("csv", report.Format);
        Assert.Equal("/api/Reports/monthly.csv", report.Url);
        Assert.Equal("Скачать CSV (.csv)", report.Label);
        Assert.Contains("Year, Month, OilVol, WaterVol, WaterCutPct", report.Summary);
    }

    [Fact]
    public async Task Generate_WellXlsx_ReturnsWellReportUrl()
    {
        var tool = new GeopulseReportTools();

        var report = await tool.GenerateProductionReportAsync("well", 5351);

        Assert.Equal("well", report.Scope);
        Assert.Equal(5351, report.NpdWellBoreCode);
        Assert.Equal("/api/Reports/wells/5351.xlsx", report.Url);
        Assert.Equal("Скачать Excel (.xlsx)", report.Label);
        Assert.Equal(new[] { "Скважина", "Помесячно" }, report.Sheets);
        Assert.Contains("5351", report.Summary);
    }

    [Theory]
    [InlineData("well", 5351, "csv")]
    public async Task Generate_WellCsv_IsRejected(string scope, int? code, string format)
    {
        var tool = new GeopulseReportTools();

        var error = await Assert.ThrowsAsync<ArgumentException>(
            () => tool.GenerateProductionReportAsync(scope, code, format));
        Assert.Contains("CSV", error.Message);
    }

    [Theory]
    [InlineData("unknown", null, "xlsx")]
    [InlineData("well", null, "xlsx")]
    [InlineData("well", 0, "xlsx")]
    [InlineData("field", null, "pdf")]
    [InlineData("", null, "xlsx")]
    public async Task Generate_InvalidParameters_Throw(string scope, int? code, string format)
    {
        var tool = new GeopulseReportTools();

        await Assert.ThrowsAsync<ArgumentException>(
            () => tool.GenerateProductionReportAsync(scope, code, format));
    }
}
