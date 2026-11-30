using System.Text.Json;
using System.Text.Json.Serialization;

namespace GeoPulse.WebAPI.Forecast
{
    /// <summary>Метрики качества моделей прогноза (из Models/forecast_metrics.json).</summary>
    public sealed class ForecastMetrics
    {
        [JsonPropertyName("oilMae")]
        public double? OilMae { get; init; }

        [JsonPropertyName("oilMape")]
        public double? OilMape { get; init; }

        [JsonPropertyName("waterCutMae")]
        public double? WaterCutMae { get; init; }

        [JsonPropertyName("waterCutMape")]
        public double? WaterCutMape { get; init; }
    }

    /// <summary>Чтение метрик модели из JSON; при отсутствии файла — пустые метрики (null-поля).</summary>
    public static class ForecastMetricsLoader
    {
        /// <summary>Загружает метрики; при любой ошибке возвращает пустой объект без исключения.</summary>
        public static ForecastMetrics Load(string path)
        {
            if (!File.Exists(path))
            {
                return new ForecastMetrics();
            }

            try
            {
                var json = File.ReadAllText(path);
                return JsonSerializer.Deserialize<ForecastMetrics>(
                    json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new ForecastMetrics();
            }
            catch
            {
                return new ForecastMetrics();
            }
        }
    }
}
