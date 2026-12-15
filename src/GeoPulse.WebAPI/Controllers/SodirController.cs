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
        private readonly ISodirWellboreLocationRepository _wellbores;

        /// <summary>Конструктор.</summary>
        public SodirController(ISodirPolygonRepository polygons, ISodirWellboreLocationRepository wellbores)
        {
            _polygons = polygons;
            _wellbores = wellbores;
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

        /// <summary>GeoJSON FeatureCollection устьев стволов SODIR (точки WGS84).</summary>
        /// <param name="fieldName">Фильтр по имени месторождения; пусто — все стволы SODIR.</param>
        /// <param name="cancellationToken">Токен отмены.</param>
        [HttpGet("wellbores")]
        [ProducesResponseType(typeof(JsonObject), StatusCodes.Status200OK)]
        public async Task<IActionResult> GetWellbores(
            [FromQuery] string? fieldName,
            CancellationToken cancellationToken)
        {
            var wellbores = await _wellbores.GetWellboresAsync(fieldName, cancellationToken);
            var features = new JsonArray();

            foreach (var wellbore in wellbores)
            {
                features.Add(new JsonObject
                {
                    ["type"] = "Feature",
                    ["geometry"] = new JsonObject
                    {
                        ["type"] = "Point",
                        ["coordinates"] = new JsonArray(wellbore.Longitude, wellbore.Latitude)
                    },
                    ["properties"] = new JsonObject
                    {
                        ["npdidWellbore"] = wellbore.NpdidWellbore,
                        ["wellboreName"] = wellbore.WellboreName,
                        ["fieldName"] = wellbore.FieldName,
                        ["purpose"] = wellbore.Purpose
                    }
                });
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