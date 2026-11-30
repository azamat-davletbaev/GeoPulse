namespace GeoPulse.WebAPI.Forecast
{
    /// <summary>
    /// Формирование вектора признаков для парного прогноза (нефть + обводнённость).
    /// Порядок и формулы строго совпадают с ml/train_forecast.py (FEATURES / build_features):
    /// 0 oil_lag_1, 1 oil_lag_2, 2 oil_lag_3, 3 oil_lag_6, 4 water_cut_lag_1,
    /// 5 oil_roll_mean_3, 6 oil_trend, 7 sin_month, 8 cos_month,
    /// 9 cum_oil (накопленная нефть, м³), 10 cum_liquid (накопленная жидкость, м³),
    /// 11 decline_rate_3 (относительный темп падения за 3 мес).
    /// Лаги считаются по суточному дебиту (м³/сут) от последнего элемента хронологической истории.
    /// </summary>
    public static class ForecastFeatures
    {
        /// <summary>Число признаков на входе ONNX-моделей.</summary>
        public const int FeatureCount = 12;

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
        /// <paramref name="oilRate"/> и <paramref name="waterRate"/> — истории суточного дебита (длина ≥ 6),
        /// лаги берутся от хвоста; <paramref name="cumOil"/> и <paramref name="cumLiquid"/> — накопленные
        /// отборы (м³) к последнему известному месяцу.
        /// </summary>
        public static float[] Build(
            IReadOnlyList<double> oilRate,
            IReadOnlyList<double> waterRate,
            double cumOil,
            double cumLiquid,
            int targetMonth)
        {
            var n = oilRate.Count;
            var oilLag1 = oilRate[n - 1];
            var oilLag2 = oilRate[n - 2];
            var oilLag3 = oilRate[n - 3];
            var oilLag6 = oilRate[n - 6];
            var wcLag1 = WaterCut(oilRate[n - 1], waterRate[n - 1]);
            var roll3 = (oilLag1 + oilLag2 + oilLag3) / 3.0;
            var trend = oilLag1 / (roll3 + Epsilon);
            var m = (double)targetMonth;
            var sinMonth = Math.Sin(2.0 * Math.PI * m / 12.0);
            var cosMonth = Math.Cos(2.0 * Math.PI * m / 12.0);
            // Относительное падение за 3 месяца: 1 − q[n−1]/q[n−4]; зажимаем, чтобы шум не взрывал признак.
            var declineRate3 = 1.0 - oilLag1 / (oilRate[n - 4] + Epsilon);
            declineRate3 = Math.Clamp(declineRate3, -5.0, 5.0);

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
                (float)cosMonth,
                (float)cumOil,
                (float)cumLiquid,
                (float)declineRate3
            };
        }
    }
}
