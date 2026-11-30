namespace GeoPulse.WebAPI.Forecast
{
    /// <summary>
    /// Формирование вектора признаков для парного прогноза (нефть + обводнённость).
    /// Порядок и формулы строго совпадают с ml/train_forecast.py (FEATURES / build_features):
    /// 0 oil_lag_1, 1 oil_lag_2, 2 oil_lag_3, 3 oil_lag_6, 4 water_cut_lag_1,
    /// 5 oil_roll_mean_3, 6 oil_trend, 7 sin_month, 8 cos_month.
    /// Лаги считаются от последнего элемента истории (она хронологическая).
    /// </summary>
    public static class ForecastFeatures
    {
        /// <summary>Число признаков на входе ONNX-моделей.</summary>
        public const int FeatureCount = 9;

        /// <summary>Защита от деления на ноль и неопределённой обводнённости.</summary>
        public const double Epsilon = 1e-6;

        /// <summary>Верхняя граница прогнозируемой обводнённости (доли), чтобы вода не взрывалась при wc → 1.</summary>
        public const double WaterCutClipMax = 0.995;

        /// <summary>Обводнённость: вода / (нефть + вода), при нулевом дебите — 0.</summary>
        public static double WaterCut(double oil, double water)
        {
            var total = oil + water;
            return total <= Epsilon ? 0.0 : water / total;
        }

        /// <summary>
        /// Строит вектор признаков float32 для прогноза месяца <paramref name="targetMonth"/>.
        /// <paramref name="oil"/> и <paramref name="water"/> — истории (длина ≥ 6), лаги берутся от хвоста.
        /// </summary>
        public static float[] Build(IReadOnlyList<double> oil, IReadOnlyList<double> water, int targetMonth)
        {
            var n = oil.Count;
            var oilLag1 = oil[n - 1];
            var oilLag2 = oil[n - 2];
            var oilLag3 = oil[n - 3];
            var oilLag6 = oil[n - 6];
            var wcLag1 = WaterCut(oil[n - 1], water[n - 1]);
            var roll3 = (oilLag1 + oilLag2 + oilLag3) / 3.0;
            var trend = oilLag1 / (roll3 + Epsilon);
            var m = (double)targetMonth;
            var sinMonth = Math.Sin(2.0 * Math.PI * m / 12.0);
            var cosMonth = Math.Cos(2.0 * Math.PI * m / 12.0);

            return new[]
            {
                (float)oilLag1,
                (float)oilLag2,
                (float)oilLag3,
                (float)oilLag6,
                (float)wcLag1,
                (float)roll3,
                (float)trend,
                (float)sinMonth,
                (float)cosMonth
            };
        }
    }
}
