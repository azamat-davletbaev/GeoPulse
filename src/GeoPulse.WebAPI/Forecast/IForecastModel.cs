namespace GeoPulse.WebAPI.Forecast
{
    /// <summary>
    /// Порт одной ONNX-модели прогноза (нефть или обводнённость). Абстракция позволяет
    /// подменять реальный инференс фейком в юнит-тестах.
    /// </summary>
    public interface IForecastModel
    {
        /// <summary>Модель загружена и готова к инференсу.</summary>
        bool IsAvailable { get; }

        /// <summary>Предсказание по вектору признаков (ровно <see cref="ForecastFeatures.FeatureCount"/> элементов).</summary>
        float Predict(ReadOnlyMemory<float> features);
    }
}
