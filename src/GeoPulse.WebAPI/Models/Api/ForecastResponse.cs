namespace GeoPulse.WebAPI.Models.Api
{
    /// <summary>Точка помесячного ряда добычи (факт или прогноз): нефть и вода, м³.</summary>
    public record ForecastPointDto
    {
        public int Year { get; init; }

        public int Month { get; init; }

        public double Oil { get; init; }

        public double Water { get; init; }
    }

    /// <summary>Граница факта и прогноза — последний фактический месяц.</summary>
    public record ForecastBoundaryDto
    {
        public int Year { get; init; }

        public int Month { get; init; }
    }

    /// <summary>Метрики качества моделей на отложенной выборке (нефть + обводнённость).</summary>
    public record ForecastMetricsDto
    {
        public double? OilMae { get; init; }

        public double? OilMape { get; init; }

        public double? WaterCutMae { get; init; }

        public double? WaterCutMape { get; init; }
    }

    /// <summary>Ответ /api/forecast: фактические точки, прогноз, граница и метрики.</summary>
    public record ForecastResponseDto
    {
        public IReadOnlyList<ForecastPointDto> Actual { get; init; } = Array.Empty<ForecastPointDto>();

        public IReadOnlyList<ForecastPointDto> Forecast { get; init; } = Array.Empty<ForecastPointDto>();

        public ForecastBoundaryDto? Boundary { get; init; }

        public ForecastMetricsDto? Metrics { get; init; }
    }
}
