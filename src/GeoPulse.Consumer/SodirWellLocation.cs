using GeoPulse.Core.Geometry;

namespace GeoPulse.Consumer
{
    /// <summary>
    /// Преобразование координат устья ствола SODIR из ED50 (градусы) в WGS84 с проверкой
    /// валидности (не null/не ноль/в пределах норвежского шельфа) и округлением до 7 знаков.
    /// </summary>
    public static class SodirWellLocation
    {
        /// <summary>Число знаков после запятой при округлении координат WGS84 (≈1 см).</summary>
        public const int CoordinateDecimals = 7;

        /// <summary>Минимальная широта норвежского шельфа, градусы.</summary>
        public const double MinShelfLatitude = 56.0;

        /// <summary>Максимальная широта норвежского шельфа, градусы.</summary>
        public const double MaxShelfLatitude = 72.0;

        /// <summary>Минимальная долгота норвежского шельфа, градусы.</summary>
        public const double MinShelfLongitude = -4.0;

        /// <summary>Максимальная долгота норвежского шельфа, градусы.</summary>
        public const double MaxShelfLongitude = 32.0;

        /// <summary>
        /// Проверяет ED50-координаты и пересчитывает их в WGS84 (округление до 7 знаков).
        /// Возвращает false для пустых, нулевых или выходящих за пределы шельфа координат.
        /// </summary>
        public static bool TryConvertToWgs84(
            double? nsDecDeg,
            double? ewDecDeg,
            out double latitude,
            out double longitude)
        {
            latitude = 0;
            longitude = 0;

            if (nsDecDeg is null || ewDecDeg is null)
            {
                return false;
            }

            var ed50Lat = nsDecDeg.Value;
            var ed50Lon = ewDecDeg.Value;
            if (ed50Lat == 0.0 || ed50Lon == 0.0)
            {
                return false;
            }

            if (ed50Lat < MinShelfLatitude || ed50Lat > MaxShelfLatitude ||
                ed50Lon < MinShelfLongitude || ed50Lon > MaxShelfLongitude)
            {
                return false;
            }

            var (wgsLat, wgsLon) = CoordinateTransform.Ed50DegreesToWgs84(ed50Lat, ed50Lon);
            latitude = Math.Round(wgsLat, CoordinateDecimals);
            longitude = Math.Round(wgsLon, CoordinateDecimals);
            return true;
        }
    }
}
