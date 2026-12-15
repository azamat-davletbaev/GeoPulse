using System.Net;
using System.Text.Json;

namespace GeoPulse.Tests.Contract;

/// <summary>
/// Контрактные тесты GET /api/sodir/licences и GET /api/sodir/fields: валидный
/// GeoJSON FeatureCollection, метаданные в properties и пропуск битой геометрии.
/// </summary>
public sealed class SodirContractTests
{
    private const string PolygonGeoJson =
        "{\"type\":\"Polygon\",\"coordinates\":[[[2.45,59.16],[2.50,59.16],[2.50,59.20],[2.45,59.20],[2.45,59.16]]]}";

    [Fact]
    public async Task GetLicences_ReturnsFeatureCollection_WithMetadata()
    {
        var licences = new[]
        {
            new SodirLicenceGeometry
            {
                NpdidLicence = 20756,
                Name = "001",
                Status = "ACTIVE",
                MainArea = "North sea",
                PhaseCurrent = "PRODUCTION EXTENDED",
                FactMapUrl = "https://factmaps.sodir.no/map/redirect/LicActive.ashx?id=20756",
                GeometryGeoJson = PolygonGeoJson
            }
        };

        var (app, client) = await ApiTestHost.StartAsync(services =>
            services.AddSingleton<ISodirPolygonRepository>(new FakeSodirPolygonRepository(licences: licences)));

        try
        {
            var response = await client.GetAsync("/api/sodir/licences");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var body = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            Assert.Equal("FeatureCollection", root.GetProperty("type").GetString());

            var feature = Assert.Single(root.GetProperty("features").EnumerateArray());
            Assert.Equal("Feature", feature.GetProperty("type").GetString());
            Assert.Equal(20756, feature.GetProperty("id").GetInt32());
            Assert.Equal("Polygon", feature.GetProperty("geometry").GetProperty("type").GetString());

            var props = feature.GetProperty("properties");
            Assert.Equal("001", props.GetProperty("name").GetString());
            Assert.Equal("ACTIVE", props.GetProperty("status").GetString());
            Assert.Equal("North sea", props.GetProperty("mainArea").GetString());
            Assert.Equal("PRODUCTION EXTENDED", props.GetProperty("phaseCurrent").GetString());
            Assert.True(props.TryGetProperty("factMapUrl", out _));
        }
        finally
        {
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task GetFields_ReturnsFeatureCollection_WithMetadata()
    {
        var fields = new[]
        {
            new SodirFieldGeometry
            {
                NpdidField = 43437,
                FieldName = "ALBUSKJELL",
                CurrentActivityStatus = "Producing",
                MainArea = "North sea",
                HcType = "GAS/CONDENSATE",
                FactMapUrl = "https://factmaps.sodir.no/map/redirect/fld.ashx?id=43437",
                GeometryGeoJson = PolygonGeoJson
            }
        };

        var (app, client) = await ApiTestHost.StartAsync(services =>
            services.AddSingleton<ISodirPolygonRepository>(new FakeSodirPolygonRepository(fields: fields)));

        try
        {
            var response = await client.GetAsync("/api/sodir/fields");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var body = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            Assert.Equal("FeatureCollection", root.GetProperty("type").GetString());

            var feature = Assert.Single(root.GetProperty("features").EnumerateArray());
            Assert.Equal(43437, feature.GetProperty("id").GetInt32());
            Assert.Equal("Polygon", feature.GetProperty("geometry").GetProperty("type").GetString());

            var props = feature.GetProperty("properties");
            Assert.Equal("ALBUSKJELL", props.GetProperty("fieldName").GetString());
            Assert.Equal("Producing", props.GetProperty("currentActivityStatus").GetString());
            Assert.Equal("North sea", props.GetProperty("mainArea").GetString());
            Assert.Equal("GAS/CONDENSATE", props.GetProperty("hcType").GetString());
            Assert.True(props.TryGetProperty("factMapUrl", out _));
        }
        finally
        {
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task GetLicences_SkipsFeatureWithInvalidGeometry()
    {
        var licences = new[]
        {
            new SodirLicenceGeometry { NpdidLicence = 1, Name = "001", GeometryGeoJson = PolygonGeoJson },
            new SodirLicenceGeometry { NpdidLicence = 2, Name = "002", GeometryGeoJson = "not json" }
        };

        var (app, client) = await ApiTestHost.StartAsync(services =>
            services.AddSingleton<ISodirPolygonRepository>(new FakeSodirPolygonRepository(licences: licences)));

        try
        {
            var response = await client.GetAsync("/api/sodir/licences");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var body = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(body);
            var features = doc.RootElement.GetProperty("features").EnumerateArray().ToList();
            var feature = Assert.Single(features);
            Assert.Equal(1, feature.GetProperty("id").GetInt32());
        }
        finally
        {
            await app.DisposeAsync();
        }
    }
}