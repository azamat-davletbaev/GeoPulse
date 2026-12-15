namespace GeoPulse.Tests.Unit;

/// <summary>
/// Юнит-тесты <see cref="SodirWellLocation.TryConvertToWgs84"/>: пересчёт ED50 → WGS84
/// с округлением до 7 знаков и отбраковка пустых/нулевых/внешельфовых координат.
/// </summary>
public sealed class SodirWellLocationTests
{
    [Fact]
    public void TryConvertToWgs84_ValidEd50_ReturnsRoundedWgs84()
    {
        const double ed50Lat = 56.931961;
        const double ed50Lon = 2.671294;

        var ok = SodirWellLocation.TryConvertToWgs84(ed50Lat, ed50Lon, out var lat, out var lon);

        Assert.True(ok);
        var (expectedLat, expectedLon) = CoordinateTransform.Ed50DegreesToWgs84(ed50Lat, ed50Lon);
        Assert.Equal(Math.Round(expectedLat, SodirWellLocation.CoordinateDecimals), lat);
        Assert.Equal(Math.Round(expectedLon, SodirWellLocation.CoordinateDecimals), lon);
        // Округление ровно до 7 знаков (idempotent).
        Assert.Equal(lat, Math.Round(lat, SodirWellLocation.CoordinateDecimals));
        Assert.Equal(lon, Math.Round(lon, SodirWellLocation.CoordinateDecimals));
    }

    [Theory]
    [InlineData(null, 2.671294)]
    [InlineData(56.931961, null)]
    [InlineData(null, null)]
    public void TryConvertToWgs84_MissingCoordinate_ReturnsFalse(double? ns, double? ew)
    {
        Assert.False(SodirWellLocation.TryConvertToWgs84(ns, ew, out _, out _));
    }

    [Theory]
    [InlineData(0.0, 2.671294)]
    [InlineData(56.931961, 0.0)]
    public void TryConvertToWgs84_ZeroCoordinate_ReturnsFalse(double ns, double ew)
    {
        Assert.False(SodirWellLocation.TryConvertToWgs84(ns, ew, out _, out _));
    }

    [Theory]
    [InlineData(10.0, 2.671294)]   // южнее шельфа
    [InlineData(80.0, 2.671294)]   // севернее шельфа
    [InlineData(56.931961, -30.0)] // западнее шельфа
    [InlineData(56.931961, 60.0)]  // восточнее шельфа
    public void TryConvertToWgs84_OutOfShelfBounds_ReturnsFalse(double ns, double ew)
    {
        Assert.False(SodirWellLocation.TryConvertToWgs84(ns, ew, out _, out _));
    }
}
