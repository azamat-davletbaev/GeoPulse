using GeoPulse.Core.Repositories;
using GeoPulse.WebAPI.Forecast;
using GeoPulse.WebAPI.Models.Api;
using Microsoft.AspNetCore.Mvc;

namespace GeoPulse.WebAPI.Controllers
{
    /// <summary>ML-прогноз добычи нефти и воды (CatBoost → ONNX) на 6 месяцев вперёд.</summary>
    [ApiController]
    [Route("api/forecast")]
    [Produces("application/json")]
    public class ForecastController : ControllerBase
    {
        private readonly ForecastService _forecast;
        private readonly IWellRepository _wells;

        /// <summary>Конструктор.</summary>
        public ForecastController(ForecastService forecast, IWellRepository wells)
        {
            _forecast = forecast;
            _wells = wells;
        }

        /// <summary>Прогноз по месторождению (wellId не задан) или по одной скважине.</summary>
        /// <param name="wellId">Внутренний идентификатор скважины; не задан — прогноз по месторождению.</param>
        /// <param name="cancellationToken">Токен отмены.</param>
        [HttpGet]
        [ProducesResponseType(typeof(ForecastResponseDto), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
        public async Task<ActionResult<ForecastResponseDto>> GetForecast(
            [FromQuery] int? wellId,
            CancellationToken cancellationToken)
        {
            if (!_forecast.IsAvailable)
            {
                return Problem(
                    title: "Прогноз недоступен",
                    detail: "ML-модель не загружена: файлы Models/oil_forecast.onnx и Models/watercut_forecast.onnx отсутствуют.",
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            if (wellId.HasValue && await _wells.GetByIdAsync(wellId.Value, cancellationToken) is null)
            {
                return Problem(
                    title: "Скважина не найдена",
                    detail: $"Скважина с id {wellId.Value} отсутствует в базе.",
                    statusCode: StatusCodes.Status404NotFound);
            }

            var result = await _forecast.ForecastAsync(wellId, cancellationToken);
            return Ok(result);
        }
    }
}
