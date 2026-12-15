using System.Text.Json;

namespace GeoPulse.Tests.Unit;

/// <summary>
/// Юнит-тесты WKT → GeoJSON конвертера: POLYGON/MULTIPOLYGON, внутренние кольца,
/// объединение блоков через ConvertMany, пересчёт ED50→WGS84 и обработка невалидного WKT.
/// </summary>
public sealed class WktGeoJsonTests
{
    private const string SimplePolygon =
        "POLYGON ((2.45 59.16, 2.50 59.16, 2.50 59.20, 2.45 59.20, 2.45 59.16))";

    [Fact]
    public void TryConvert_Polygon_ProducesWgs84GeoJson()
    {
        var ok = WktGeoJson.TryConvert(SimplePolygon, out var geoJson);

        Assert.True(ok);
        using var doc = JsonDocument.Parse(geoJson);
        Assert.Equal("Polygon", doc.RootElement.GetProperty("type").GetString());

        var rings = doc.RootElement.GetProperty("coordinates");
        Assert.Equal(1, rings.GetArrayLength());
        var firstPoint = rings[0][0];

        // WKT-точка (2.45 59.16) = (lon, lat) в ED50; GeoJSON-точка = [lon, lat] в WGS84.
        var (wgsLat, wgsLon) = CoordinateTransform.Ed50DegreesToWgs84(59.16, 2.45);
        Assert.Equal(Math.Round(wgsLon, 7, MidpointRounding.AwayFromZero), firstPoint[0].GetDouble(), 7);
        Assert.Equal(Math.Round(wgsLat, 7, MidpointRounding.AwayFromZero), firstPoint[1].GetDouble(), 7);
    }

    [Fact]
    public void TryConvert_PolygonWithHole_PreservesBothRings()
    {
        const string wkt =
            "POLYGON ((2.40 59.10, 2.60 59.10, 2.60 59.30, 2.40 59.30, 2.40 59.10), " +
            "(2.50 59.20, 2.55 59.20, 2.55 59.25, 2.50 59.25, 2.50 59.20))";

        var ok = WktGeoJson.TryConvert(wkt, out var geoJson);

        Assert.True(ok);
        using var doc = JsonDocument.Parse(geoJson);
        Assert.Equal("Polygon", doc.RootElement.GetProperty("type").GetString());
        Assert.Equal(2, doc.RootElement.GetProperty("coordinates").GetArrayLength());
    }

    [Fact]
    public void TryConvert_MultiPolygon_ProducesMultiPolygon()
    {
        const string wkt =
            "MULTIPOLYGON (((2.90 56.65, 2.91 56.65, 2.91 56.66, 2.90 56.66, 2.90 56.65)), " +
            "((3.00 56.70, 3.01 56.70, 3.01 56.71, 3.00 56.71, 3.00 56.70)))";

        var ok = WktGeoJson.TryConvert(wkt, out var geoJson);

        Assert.True(ok);
        using var doc = JsonDocument.Parse(geoJson);
        Assert.Equal("MultiPolygon", doc.RootElement.GetProperty("type").GetString());
        Assert.Equal(2, doc.RootElement.GetProperty("coordinates").GetArrayLength());
    }

    [Fact]
    public void ConvertMany_SingleWkt_ReturnsPolygon()
    {
        var result = WktGeoJson.ConvertMany(new[] { SimplePolygon }, out var skipped);

        Assert.NotNull(result);
        Assert.Equal(0, skipped);
        using var doc = JsonDocument.Parse(result!);
        Assert.Equal("Polygon", doc.RootElement.GetProperty("type").GetString());
    }

    [Fact]
    public void ConvertMany_MultipleBlocks_MergesIntoMultiPolygon()
    {
        const string other =
            "POLYGON ((3.00 60.00, 3.10 60.00, 3.10 60.10, 3.00 60.10, 3.00 60.00))";

        var result = WktGeoJson.ConvertMany(new[] { SimplePolygon, other }, out var skipped);

        Assert.NotNull(result);
        Assert.Equal(0, skipped);
        using var doc = JsonDocument.Parse(result!);
        Assert.Equal("MultiPolygon", doc.RootElement.GetProperty("type").GetString());
        Assert.Equal(2, doc.RootElement.GetProperty("coordinates").GetArrayLength());
    }

    [Fact]
    public void ConvertMany_InvalidAndEmptyWkt_SkippedAndReturnsNullWhenNoValid()
    {
        var result = WktGeoJson.ConvertMany(new string?[] { "POLYGON ((broken", "", null }, out var skipped);

        Assert.Null(result);
        Assert.Equal(3, skipped);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("LINESTRING (2.45 59.16, 2.50 59.16)")]
    [InlineData("POLYGON ((2.45 59.16, 2.50 59.16)")]
    [InlineData("POLYGON ((2.45 59.16, 2.50 59.16)) trailing")]
    public void TryConvert_InvalidWkt_ReturnsFalse(string? wkt)
    {
        Assert.False(WktGeoJson.TryConvert(wkt, out _));
    }
}