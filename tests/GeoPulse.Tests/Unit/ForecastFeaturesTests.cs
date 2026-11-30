namespace GeoPulse.Tests.Unit;

/// <summary>
/// Юнит-тесты формирования вектора признаков прогноза: порядок и формулы строго
/// совпадают с ml/train_forecast.py (FEATURES), признаки — по суточному дебиту плюс
/// накопленные отборы и относительный темп падения за 3 месяца.
/// </summary>
public sealed class ForecastFeaturesTests
{
    [Fact]
    public void Build_WithKnownHistory_ComputesFeaturesInCanonicalOrder()
    {
        double[] oilRate = { 100, 110, 120, 130, 140, 150 };
        double[] waterRate = { 10, 12, 14, 16, 18, 20 };

        var features = ForecastFeatures.Build(oilRate, waterRate, cumOil: 1000, cumLiquid: 1200, targetMonth: 7);

        Assert.Equal(ForecastFeatures.FeatureCount, features.Length);
        Assert.Equal(150f, features[0], 3); // oil_lag_1
        Assert.Equal(140f, features[1], 3); // oil_lag_2
        Assert.Equal(130f, features[2], 3); // oil_lag_3
        Assert.Equal(100f, features[3], 3); // oil_lag_6
        Assert.Equal(20f / 170f, features[4], 3); // water_cut_lag_1
        Assert.Equal(140f, features[5], 3); // oil_roll_mean_3 = (130+140+150)/3
        Assert.Equal(150f / 140f, features[6], 3); // oil_trend
        Assert.Equal(-0.5f, features[7], 3); // sin(2*pi*7/12)
        Assert.Equal((float)Math.Cos(2 * Math.PI * 7 / 12), features[8], 3); // cos_month
        Assert.Equal(1000f, features[9], 1); // cum_oil
        Assert.Equal(1200f, features[10], 1); // cum_liquid
        Assert.Equal(-0.25f, features[11], 3); // decline_rate_3 = 1 - 150/120
    }

    [Fact]
    public void WaterCut_HandlesEdgeCases()
    {
        Assert.Equal(0.0, ForecastFeatures.WaterCut(0, 0));
        Assert.Equal(1.0, ForecastFeatures.WaterCut(0, 100), 10);
        Assert.Equal(0.5, ForecastFeatures.WaterCut(50, 50), 10);
    }
}
