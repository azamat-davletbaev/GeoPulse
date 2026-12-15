using System.Text.Json;
using System.Text.Json.Nodes;
using GeoPulse.Core.Repositories;
using Microsoft.AspNetCore.Mvc;

namespace GeoPulse.WebAPI.Controllers
{
    /// <summary>
    /// Геометрии SODIR для карты: активные лицензии и контуры месторождений в формате
    /// GeoJSON FeatureCollection (WGS84). Read-only; строки без geometry_geojson
    /// отфильтрованы в репозитории (AsNoTracking).
    /// </summary>
    [ApiController]
    [Route("api/sodir")]
    [Produces("application/json")]
    public class SodirController : ControllerBase
    {
        private readonly ISodirPolygonRepository _polygons;

        /// <summary>Конструктор.</summary>
        public SodirController(ISodirPolygonRepository polygons)
        {
            _polygons = polygons;
        }

        /// <summary>GeoJSON FeatureCollection активных лицензий SODIR.</summary>
        /// <param name="cancellationToken">Токен отмены.</param>
        [HttpGet("licences")]
        [ProducesResponseType(typeof(JsonObject), StatusCodes.Status200OK)]
        public async Task<IActionResult> GetLicences(CancellationToken cancellationToken)
        {
            var licences = await _polygons.GetLicencePolygonsAsync(cancellationToken);
            var features = new JsonArray();

            foreach (var licence in licences)
            {
                var feature = BuildFeature(
                    licence.NpdidLicence,
                    licence.GeometryGeoJson,
                    new JsonObject
                    {
                        ["name"] = licence.Name,
                        ["status"] = licence.Status,
                        ["mainArea"] = licence.MainArea,
                        ["phaseCurrent"] = licence.PhaseCurrent,
                        ["factMapUrl"] = licence.FactMapUrl
                    });
                if (feature is not null)
                {
                    features.Add(feature);
                }
            }

            return Ok(new JsonObject { ["type"] = "FeatureCollection", ["features"] = features });
        }

        /// <summary>GeoJSON FeatureCollection контуров месторождений SODIR.</summary>
        /// <param name="cancellationToken">Токен отмены.</param>
        [HttpGet("fields")]
        [ProducesResponseType(typeof(JsonObject), StatusCodes.Status200OK)]
        public async Task<IActionResult> GetFields(CancellationToken cancellationToken)
        {
            var fields = await _polygons.GetFieldPolygonsAsync(cancellationToken);
            var features = new JsonArray();

            foreach (var field in fields)
            {
                var feature = BuildFeature(
                    field.NpdidField,
                    field.GeometryGeoJson,
                    new JsonObject
                    {
                        ["fieldName"] = field.FieldName,
                        ["currentActivityStatus"] = field.CurrentActivityStatus,
                        ["mainArea"] = field.MainArea,
                        ["hcType"] = field.HcType,
                        ["factMapUrl"] = field.FactMapUrl
                    });
                if (feature is not null)
                {
                    features.Add(feature);
                }
            }

            return Ok(new JsonObject { ["type"] = "FeatureCollection", ["features"] = features });
        }

        private static JsonObject? BuildFeature(int id, string? geometryGeoJson, JsonObject properties)
        {
            var geometry = ParseGeometry(geometryGeoJson);
            if (geometry is null)
            {
                return null;
            }

            return new JsonObject
            {
                ["type"] = "Feature",
                ["id"] = id,
                ["geometry"] = geometry,
                ["properties"] = properties
            };
        }

        private static JsonNode? ParseGeometry(string? geometryGeoJson)
        {
            if (string.IsNullOrWhiteSpace(geometryGeoJson))
            {
                return null;
            }

            try
            {
                return JsonNode.Parse(geometryGeoJson);
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }
}