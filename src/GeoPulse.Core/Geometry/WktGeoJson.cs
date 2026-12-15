using System.Globalization;
using System.Text.Json.Nodes;

namespace GeoPulse.Core.Geometry
{
    /// <summary>
    /// Преобразование WKT (POLYGON / MULTIPOLYGON) в GeoJSON (WGS84) без внешних ГИС-зависимостей.
    /// Входные координаты SODIR — ED50 geographic (EPSG:4230, градусы); каждая вершина
    /// пересчитывается в WGS84 (EPSG:4326) через <see cref="CoordinateTransform.Ed50DegreesToWgs84"/>
    /// и округляется до 7 знаков (≈1 см), чтобы не раздувать jsonb и трафик.
    /// Порядок координат GeoJSON — [долгота, широта]; порядок точек WKT — (долгота широта).
    /// </summary>
    public static class WktGeoJson
    {
        private const int CoordinateDecimals = 7;

        private readonly record struct Point(double Lon, double Lat);

        /// <summary>Полигон = кольца: первое — внешнее, последующие — дырки.</summary>
        private sealed class Polygon
        {
            public List<List<Point>> Rings { get; } = new();
        }

        /// <summary>
        /// Преобразует один WKT в GeoJSON-строку (WGS84). Возвращает false для пустого или
        /// невалидного WKT. Один полигон → <c>Polygon</c>, несколько → <c>MultiPolygon</c>.
        /// </summary>
        public static bool TryConvert(string? wkt, out string geoJson)
        {
            geoJson = string.Empty;
            if (!TryParse(wkt, out var polygons) || polygons.Count == 0)
            {
                return false;
            }

            geoJson = Serialize(polygons);
            return true;
        }

        /// <summary>
        /// Преобразует набор WKT одного объекта (например, блоков одной лицензии) в единый
        /// GeoJSON: один полигон → <c>Polygon</c>, несколько → <c>MultiPolygon</c>.
        /// Невалидные/пустые WKT пропускаются и считаются в <paramref name="skipped"/>.
        /// Возвращает null, если не удалось разобрать ни одного полигона.
        /// </summary>
        public static string? ConvertMany(IEnumerable<string?> wkts, out int skipped)
        {
            skipped = 0;
            var polygons = new List<Polygon>();
            foreach (var wkt in wkts)
            {
                if (TryParse(wkt, out var parsed))
                {
                    polygons.AddRange(parsed);
                }
                else
                {
                    skipped++;
                }
            }

            return polygons.Count == 0 ? null : Serialize(polygons);
        }

        private static bool TryParse(string? wkt, out List<Polygon> polygons)
        {
            polygons = new List<Polygon>();
            if (string.IsNullOrWhiteSpace(wkt))
            {
                return false;
            }

            var s = wkt.Trim();
            var i = 0;
            if (!TryReadWord(s, ref i, out var word))
            {
                return false;
            }

            if (word == "POLYGON")
            {
                if (!ExpectChar(s, ref i, '(') ||
                    !TryReadPolygonBody(s, ref i, out var polygon) ||
                    !ExpectChar(s, ref i, ')'))
                {
                    return false;
                }

                polygons.Add(polygon);
            }
            else if (word == "MULTIPOLYGON")
            {
                if (!ExpectChar(s, ref i, '('))
                {
                    return false;
                }

                while (true)
                {
                    // Каждый полигон MULTIPOLYGON — это "(" + кольца + ")".
                    if (!ExpectChar(s, ref i, '(') ||
                        !TryReadPolygonBody(s, ref i, out var polygon) ||
                        !ExpectChar(s, ref i, ')'))
                    {
                        return false;
                    }

                    polygons.Add(polygon);

                    SkipWhitespace(s, ref i);
                    if (i < s.Length && s[i] == ',')
                    {
                        i++;
                        continue;
                    }

                    break;
                }

                if (!ExpectChar(s, ref i, ')'))
                {
                    return false;
                }
            }
            else
            {
                return false;
            }

            SkipWhitespace(s, ref i);
            return i >= s.Length;
        }

        // Кольца полигона: "(" point, point ... ")" ("," "(" ... ")")*.
        private static bool TryReadPolygonBody(string s, ref int i, out Polygon polygon)
        {
            polygon = new Polygon();
            while (true)
            {
                if (!TryReadRing(s, ref i, out var ring))
                {
                    return false;
                }

                polygon.Rings.Add(ring);

                SkipWhitespace(s, ref i);
                if (i < s.Length && s[i] == ',')
                {
                    i++;
                    continue;
                }

                break;
            }

            return true;
        }

        private static bool TryReadRing(string s, ref int i, out List<Point> ring)
        {
            ring = new List<Point>();
            if (!ExpectChar(s, ref i, '('))
            {
                return false;
            }

            while (true)
            {
                if (!TryReadNumber(s, ref i, out var lon) || !TryReadNumber(s, ref i, out var lat))
                {
                    return false;
                }

                ring.Add(new Point(lon, lat));

                SkipWhitespace(s, ref i);
                if (i < s.Length && s[i] == ',')
                {
                    i++;
                    continue;
                }

                break;
            }

            return ExpectChar(s, ref i, ')');
        }

        private static bool TryReadNumber(string s, ref int i, out double value)
        {
            SkipWhitespace(s, ref i);
            var start = i;
            while (i < s.Length)
            {
                var c = s[i];
                if (char.IsDigit(c) || c == '-' || c == '+' || c == '.')
                {
                    i++;
                    continue;
                }

                // Экспонента: только если следом цифра/знак (например, 1.5e-05).
                if ((c == 'e' || c == 'E') && i + 1 < s.Length &&
                    (char.IsDigit(s[i + 1]) || s[i + 1] == '-' || s[i + 1] == '+'))
                {
                    i++;
                    continue;
                }

                break;
            }

            if (i == start)
            {
                value = 0;
                return false;
            }

            return double.TryParse(
                s.AsSpan(start, i - start),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out value);
        }

        private static bool TryReadWord(string s, ref int i, out string word)
        {
            SkipWhitespace(s, ref i);
            var start = i;
            while (i < s.Length && (char.IsLetter(s[i]) || s[i] == '_'))
            {
                i++;
            }

            word = s[start..i].ToUpperInvariant();
            return word.Length > 0;
        }

        private static bool ExpectChar(string s, ref int i, char expected)
        {
            SkipWhitespace(s, ref i);
            if (i >= s.Length || s[i] != expected)
            {
                return false;
            }

            i++;
            return true;
        }

        private static void SkipWhitespace(string s, ref int i)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i]))
            {
                i++;
            }
        }

        private static string Serialize(List<Polygon> polygons)
        {
            var root = new JsonObject
            {
                ["type"] = polygons.Count == 1 ? "Polygon" : "MultiPolygon"
            };

            if (polygons.Count == 1)
            {
                root["coordinates"] = BuildPolygonCoordinates(polygons[0]);
            }
            else
            {
                var multi = new JsonArray();
                foreach (var polygon in polygons)
                {
                    multi.Add(BuildPolygonCoordinates(polygon));
                }

                root["coordinates"] = multi;
            }

            return root.ToJsonString();
        }

        private static JsonArray BuildPolygonCoordinates(Polygon polygon)
        {
            var rings = new JsonArray();
            foreach (var ring in polygon.Rings)
            {
                var ringArray = new JsonArray();
                foreach (var point in ring)
                {
                    var (wgsLat, wgsLon) = CoordinateTransform.Ed50DegreesToWgs84(point.Lat, point.Lon);
                    var lon = Math.Round(wgsLon, CoordinateDecimals, MidpointRounding.AwayFromZero);
                    var lat = Math.Round(wgsLat, CoordinateDecimals, MidpointRounding.AwayFromZero);
                    ringArray.Add(new JsonArray(JsonValue.Create(lon), JsonValue.Create(lat)));
                }

                rings.Add(ringArray);
            }

            return rings;
        }
    }
}