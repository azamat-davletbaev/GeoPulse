using GeoPulse.Core.Models;
using GeoPulse.Core.Repositories;
using GeoPulse.WebAPI.Analytics;
using GeoPulse.WebAPI.Models.Api;

namespace GeoPulse.WebAPI.Forecast
{
    /// <summary>
    /// Гибридный промышленный прогноз добычи: детерминированный Арпс + ВНФ (промышленный эталон)
    /// и Physics-Informed CatBoost/ONNX (дополнение). Целевая величина нефти — среднесуточный дебит
    /// работающей скважины q = oil/(on_stream_hrs/24). Правило остановленного фонда: если на дату
    /// прогноза скважина/месторождение остановлены, базовый прогноз без ГТМ строго 0 (без «воскрешения»).
    /// </summary>
    public sealed class ForecastService
    {
        /// <summary>Горизонт ML-прогноза, месяцев.</summary>
        public const int Horizon = 6;

        /// <summary>Минимум месяцев истории для построения признаков (нужен oil_lag_6).</summary>
        public const int MinHistoryMonths = 6;

        /// <summary>Порог времени работы, ниже которого суточный дебит не считается (месяц = простой).</summary>
        public const double MinRateOnStreamHrs = 120.0;

        /// <summary>
        /// Признак месяца остановки фонда в режиме «от конца истории»: отработано меньше 60 %
        /// времени предыдущего месяца. Так ловится последний неполный месяц работы (например,
        /// остановка Volve в 2016-09), после которого добычи уже нет.
        /// </summary>
        public const double ShutdownMonthHrsRatio = 0.6;

        /// <summary>Сколько нулевых месяцев простоя показывать в факте после остановки фонда.</summary>
        public const int ShutdownTailMonths = 3;

        /// <summary>Режим «ретропрогноз» (валидация на последних месяцах работы) — по умолчанию.</summary>
        public const string ModeRetro = "retro";

        /// <summary>Режим «прогноз от конца истории».</summary>
        public const string ModeCurrent = "current";

        /// <summary>Минимальный фактический дебит, ниже которого MAPE не считается (защита от деления на ~0).</summary>
        private const double MapeMinRate = 1.0;

        /// <summary>
        /// Верхняя граница прогнозной обводнённости базового фонда. Восстановление воды идёт как
        /// q_w = q_o·wc/(1−wc), поэтому при wc → 1 вода «взрывается»: при 99 % это ×99 к нефти.
        /// 92 % — практический предел рентабельности для фонда, у которого фактическая обводнённость
        /// ещё ниже; выше него модель следует за фактическим трендом (см. <see cref="MaxWaterCutRisePerMonth"/>).
        /// </summary>
        public const double BaseWaterCutCeiling = 0.92;

        /// <summary>
        /// Максимальный рост обводнённости за месяц (доли), если фактическая уже выше
        /// <see cref="BaseWaterCutCeiling"/>: не даёт уйти в 99–99.5 % за горизонт прогноза.
        /// </summary>
        public const double MaxWaterCutRisePerMonth = 0.02;

        private readonly IMonthlyProductionReader _analytics;
        private readonly IWellRepository _wells;
        private readonly IForecastModel _oilModel;
        private readonly IForecastModel _waterCutModel;
        private readonly ForecastMetrics _metrics;

        /// <summary>Конструктор (модели приходят как keyed-сервисы: "oil" и "watercut").</summary>
        public ForecastService(
            IMonthlyProductionReader analytics,
            IWellRepository wells,
            [FromKeyedServices("oil")] IForecastModel oilModel,
            [FromKeyedServices("watercut")] IForecastModel waterCutModel,
            ForecastMetrics metrics)
        {
            _analytics = analytics;
            _wells = wells;
            _oilModel = oilModel;
            _waterCutModel = waterCutModel;
            _metrics = metrics;
        }

        /// <summary>Обе модели загружены и готовы к инференсу.</summary>
        public bool IsAvailable => _oilModel.IsAvailable && _waterCutModel.IsAvailable;

        /// <summary>
        /// Прогноз по скважине (wellId задан) или по месторождению (wellId = null).
        /// </summary>
        /// <param name="wellId">Внутренний id скважины; null — месторождение.</param>
        /// <param name="mode">Режим: <see cref="ModeRetro"/> (по умолчанию) или <see cref="ModeCurrent"/>.</param>
        /// <param name="cutoffDate">Дата отсечки истории "yyyy-MM"; перекрывает автовыбор.</param>
        /// <param name="arpsStart">Начало окна аппроксимации Арпса "yyyy-MM" (ползунок); null — автоподбор.</param>
        /// <param name="arpsEnd">Конец окна аппроксимации Арпса "yyyy-MM" (ползунок); null — автоподбор.</param>
        /// <param name="worStart">Начало участка тренда ВНФ "yyyy-MM" (ползунок); null — автоподбор по R².</param>
        /// <param name="worEnd">Конец участка тренда ВНФ "yyyy-MM" (ползунок); null — автоподбор по R².</param>
        /// <param name="cancellationToken">Токен отмены.</param>
        public async Task<ForecastResponseDto> ForecastAsync(
            int? wellId,
            string? mode = null,
            string? cutoffDate = null,
            string? arpsStart = null,
            string? arpsEnd = null,
            string? worStart = null,
            string? worEnd = null,
            CancellationToken cancellationToken = default)
        {
            var resolvedMode = NormalizeMode(mode);
            return wellId.HasValue
                ? await ForecastSingleWellAsync(
                    wellId.Value, resolvedMode, cutoffDate, arpsStart, arpsEnd, worStart, worEnd, cancellationToken)
                : await ForecastFieldAsync(
                    resolvedMode, cutoffDate, arpsStart, arpsEnd, worStart, worEnd, cancellationToken);
        }

        private static string NormalizeMode(string? mode) =>
            string.Equals(mode, ModeCurrent, StringComparison.OrdinalIgnoreCase) ? ModeCurrent : ModeRetro;

        private async Task<ForecastResponseDto> ForecastSingleWellAsync(
            int wellId,
            string mode,
            string? cutoffDate,
            string? arpsStart,
            string? arpsEnd,
            string? worStart,
            string? worEnd,
            CancellationToken cancellationToken)
        {
            var well = await _wells.GetByIdAsync(wellId, cancellationToken);
            if (well is null || !IsProducer(well))
            {
                return new ForecastResponseDto { Mode = mode, Metrics = MapMetrics() };
            }

            var series = BuildSeries(await _analytics.GetMonthlyByWellAsync(wellId, cancellationToken));
            var cutoff = ResolveCutoff(series, mode, cutoffDate);
            var (upTo, after) = SplitAt(series, cutoff);
            var isStopped = DetermineStopped(upTo, mode);
            var ml = isStopped || upTo.Count < MinHistoryMonths
                ? ZeroForecast(cutoff, Horizon)
                : ForecastMl(upTo);
            var arps = CalculateArps(
                upTo,
                ResolveTrendWindow(arpsStart, arpsEnd, upTo),
                ResolveTrendWindow(worStart, worEnd, upTo));
            return Assemble(upTo, after, ml, arps, isStopped, mode, cutoff);
        }

        private async Task<ForecastResponseDto> ForecastFieldAsync(
            string mode,
            string? cutoffDate,
            string? arpsStart,
            string? arpsEnd,
            string? worStart,
            string? worEnd,
            CancellationToken cancellationToken)
        {
            var wells = await _wells.GetAllAsync(cancellationToken);
            var monthly = await _analytics.GetAllMonthlyAsync(cancellationToken);

            var producing = wells.Where(IsProducer).ToList();
            var byWell = monthly
                .GroupBy(m => m.WellId)
                .ToDictionary(g => g.Key, g => BuildSeries(g));

            var fieldSeries = AggregateSeries(
                producing.Select(w => byWell.TryGetValue(w.Id, out var s) ? s : new List<MonthlyPoint>()));
            if (fieldSeries.Count == 0)
            {
                return new ForecastResponseDto { Mode = mode, Metrics = MapMetrics() };
            }

            var cutoff = ResolveCutoff(fieldSeries, mode, cutoffDate);
            var (upTo, after) = SplitAt(fieldSeries, cutoff);
            var isStopped = DetermineStopped(upTo, mode);
            var arps = CalculateArps(
                upTo,
                ResolveTrendWindow(arpsStart, arpsEnd, upTo),
                ResolveTrendWindow(worStart, worEnd, upTo));

            List<ForecastPointDto> ml;
            if (isStopped)
            {
                ml = ZeroForecast(cutoff, Horizon);
            }
            else
            {
                // ML учился на уровнях скважины — прогнозируем по каждой скважине и суммируем.
                var perWell = new List<List<ForecastPointDto>>();
                foreach (var w in producing)
                {
                    if (!byWell.TryGetValue(w.Id, out var s))
                    {
                        continue;
                    }

                    var wellUpTo = s.Where(p => Compare(p, cutoff) <= 0).ToList();
                    if (wellUpTo.Count == 0)
                    {
                        continue;
                    }

                    // Скважина, закончившаяся до отсечки (нет данных на cutoff), — остановлена.
                    var endedBeforeCutoff = Compare(wellUpTo[^1], cutoff) < 0;
                    perWell.Add(endedBeforeCutoff || DetermineStopped(wellUpTo, mode) || wellUpTo.Count < MinHistoryMonths
                        ? ZeroForecast(cutoff, Horizon)
                        : ForecastMl(wellUpTo));
                }

                ml = SumForecasts(perWell, cutoff, Horizon);
            }

            return Assemble(upTo, after, ml, arps, isStopped, mode, cutoff);
        }

        /// <summary>Собирает ответ: факт/валидация в суточном дебите, ML-прогноз, Арпс+ВНФ и точность.</summary>
        private ForecastResponseDto Assemble(
            List<MonthlyPoint> upTo,
            List<MonthlyPoint> after,
            List<ForecastPointDto> ml,
            ArpsWorResult arps,
            bool isStopped,
            string mode,
            (int Year, int Month) cutoff)
        {
            // Остановленный фонд: факт доводится до нуля нулевыми месяцами простоя, оба прогноза — 0.
            var (forecastStart, fact) = PadShutdownTail(upTo, mode, isStopped);
            var actual = fact.Select(ToRatePoint).ToList();
            var validation = after.Take(Horizon).Select(ToRatePoint).ToList();
            var forecast = isStopped ? ZeroForecast(forecastStart, Horizon) : ml;

            var arpsSeries = isStopped
                ? ZeroArpsSeries(forecastStart, arps, Horizon)
                : arps.Series.Select(p => new ArpsWorPointDto
                {
                    Year = p.Year,
                    Month = p.Month,
                    OilRate = p.OilRate,
                    WaterRate = p.WaterRate,
                    WaterCut = p.WaterCut,
                    CumOil = p.CumOil,
                    CumWater = p.CumWater
                }).ToList();

            return new ForecastResponseDto
            {
                Actual = actual,
                Validation = validation,
                Boundary = new ForecastBoundaryDto { Year = cutoff.Year, Month = cutoff.Month },
                CutoffDate = $"{cutoff.Year:D4}-{cutoff.Month:D2}",
                Mode = mode,
                IsStopped = isStopped,
                EconomicLimitRate = ArpsWorCalculator.MinEconomicRate,
                Forecast = forecast,
                ArpsWor = MapArps(arps, arpsSeries, validation, isStopped, upTo),
                WorChart = MapWorChart(arps, upTo),
                MlAccuracy = ComputeAccuracy(forecast.Select(p => (p.Year, p.Month, p.Oil)), validation),
                ArpsAccuracy = isStopped
                    ? null
                    : ComputeAccuracy(arpsSeries.Select(p => (p.Year, p.Month, p.OilRate)), validation),
                Metrics = MapMetrics()
            };
        }

        /// <summary>
        /// В режиме «от конца истории» доводит линию факта до нуля: после месяца остановки
        /// добавляется не больше <see cref="ShutdownTailMonths"/> нулевых месяцев простоя.
        /// Возвращает месяц старта прогноза (последний месяц факта) и дополненный факт.
        /// </summary>
        private static ((int Year, int Month) Start, List<MonthlyPoint> Fact) PadShutdownTail(
            List<MonthlyPoint> upTo, string mode, bool isStopped)
        {
            if (upTo.Count == 0)
            {
                return ((0, 0), upTo);
            }

            var last = upTo[^1];
            if (!isStopped || mode != ModeCurrent)
            {
                return ((last.Year, last.Month), upTo);
            }

            var zeroMonths = 0;
            for (var i = upTo.Count - 1; i >= 0 && upTo[i].Oil <= 0; i--)
            {
                zeroMonths++;
            }

            var pad = Math.Max(0, ShutdownTailMonths - zeroMonths);
            if (pad == 0)
            {
                return ((last.Year, last.Month), upTo);
            }

            var fact = new List<MonthlyPoint>(upTo);
            var (year, month) = (last.Year, last.Month);
            for (var i = 0; i < pad; i++)
            {
                (year, month) = NextMonth(year, month);
                fact.Add(new MonthlyPoint(year, month, 0, 0, 0));
            }

            return ((year, month), fact);
        }

        /// <summary>Нулевая серия Арпс+ВНФ для остановленного фонда (накопления — на дату отсечки).</summary>
        private static List<ArpsWorPointDto> ZeroArpsSeries(
            (int Year, int Month) start, ArpsWorResult arps, int count)
        {
            var result = new List<ArpsWorPointDto>(count);
            var (year, month) = start;
            for (var i = 0; i < count; i++)
            {
                (year, month) = NextMonth(year, month);
                result.Add(new ArpsWorPointDto
                {
                    Year = year,
                    Month = month,
                    OilRate = 0,
                    WaterRate = 0,
                    WaterCut = 0,
                    CumOil = arps.CumOilAtCutoff,
                    CumWater = arps.CumWaterAtCutoff
                });
            }

            return result;
        }

        /// <summary>Рекурсивный ML-прогноз суточного дебита нефти и воды на <see cref="Horizon"/> месяцев.</summary>
        private List<ForecastPointDto> ForecastMl(List<MonthlyPoint> upTo)
        {
            var histOil = upTo.Select(p => EffectiveOilRate(p)).ToList();
            var histWater = upTo.Select(p => EffectiveWaterRate(p)).ToList();
            var cumOil = upTo.Sum(p => p.Oil);
            var cumLiquid = upTo.Sum(p => p.Oil + p.Water);
            var prevOil = histOil[^1];
            // Фактическая обводнённость на отсечке: от неё отсчитывается допустимый рост.
            var lastWaterCut = ForecastFeatures.WaterCut(histOil[^1], histWater[^1]);
            var last = upTo[^1];
            var (year, month) = (last.Year, last.Month);
            var forecast = new List<ForecastPointDto>(Horizon);

            for (var step = 0; step < Horizon; step++)
            {
                (year, month) = NextMonth(year, month);
                var features = ForecastFeatures.Build(histOil, histWater, cumOil, cumLiquid, month);
                // Модель прогнозирует относительный месячный коэффициент падения q_i/q_{i−1} (≥0).
                var factor = (double)_oilModel.Predict(features);
                if (!double.IsFinite(factor) || factor < 0)
                {
                    factor = 1.0;
                }

                // Монотонное затухание базового фонда: без ГТМ дебит не растёт.
                var oil = Math.Min(prevOil * factor, prevOil);
                var waterCut = Math.Clamp(
                    _waterCutModel.Predict(features), 0.0, WaterCutCeiling(lastWaterCut, step + 1));
                var water = oil * waterCut / (1.0 - waterCut);

                forecast.Add(new ForecastPointDto { Year = year, Month = month, Oil = oil, Water = water });

                histOil.Add(oil);
                histWater.Add(water);
                var days = DateTime.DaysInMonth(year, month);
                cumOil += oil * days;
                cumLiquid += (oil + water) * days;
                prevOil = oil;
            }

            return forecast;
        }

        private static ArpsWorResult CalculateArps(
            List<MonthlyPoint> upTo, TrendWindow? arpsWindow, TrendWindow? worWindow)
        {
            var months = upTo
                .Select(p => new WellMonth(
                    p.Year,
                    p.Month,
                    p.Oil,
                    p.Water,
                    p.OnStreamHrs,
                    double.IsNaN(p.OilRate) ? null : p.OilRate,
                    double.IsNaN(p.WaterRate) ? null : p.WaterRate))
                .ToList();

            // На график выводятся ровно 6 месяцев (ТЗ), но интегрирование ОИЗ внутри калькулятора
            // идёт до экономического предела (98% или 5 м³/сут) — итоговая цифра от горизонта не зависит.
            return ArpsWorCalculator.Calculate(months, Horizon, arpsWindow, worWindow);
        }

        /// <summary>
        /// Переводит пару месяцев "yyyy-MM" с ползунков в окно индексов истории. Некорректная или
        /// неполная пара (либо пустая история) означает автоподбор — возвращается null.
        /// </summary>
        private static TrendWindow? ResolveTrendWindow(string? start, string? end, List<MonthlyPoint> upTo)
        {
            if (upTo.Count == 0 || !TryParseCutoff(start, out var startMonth) ||
                !TryParseCutoff(end, out var endMonth))
            {
                return null;
            }

            var startIndex = IndexOfMonth(upTo, startMonth);
            var endIndex = IndexOfMonth(upTo, endMonth);
            return startIndex <= endIndex
                ? new TrendWindow(startIndex, endIndex)
                : new TrendWindow(endIndex, startIndex);
        }

        /// <summary>
        /// Индекс первого месяца ряда не раньше запрошенного (пропуски в истории не ломают окно);
        /// месяц после конца ряда прижимается к последнему индексу.
        /// </summary>
        private static int IndexOfMonth(List<MonthlyPoint> series, (int Year, int Month) month)
        {
            for (var i = 0; i < series.Count; i++)
            {
                if (Compare(series[i], month) >= 0)
                {
                    return i;
                }
            }

            return series.Count - 1;
        }

        /// <summary>
        /// Правило остановленного фонда: последний активный месяц (нефть &gt; 0) должен совпадать с концом
        /// истории; иначе скважина/месторождение остановлены — базовый прогноз без ГТМ строго 0.
        /// В режиме «от конца истории» дополнительно ловится месяц остановки: последний месяц работы
        /// отработал меньше 60 % времени предыдущего (неполный месяц, после которого добычи нет).
        /// </summary>
        private static bool DetermineStopped(List<MonthlyPoint> upTo, string mode)
        {
            if (upTo.Count == 0)
            {
                return true;
            }

            var lastActive = -1;
            for (var i = upTo.Count - 1; i >= 0; i--)
            {
                if (upTo[i].Oil > 0)
                {
                    lastActive = i;
                    break;
                }
            }

            if (lastActive < 0 || lastActive < upTo.Count - 1)
            {
                return true;
            }

            // Последние два месяца простоя (on_stream_hrs/добыча = 0) — фонд считается остановленным.
            var from = Math.Max(0, upTo.Count - 2);
            for (var i = from; i < upTo.Count; i++)
            {
                if (upTo[i].Oil <= 0 || upTo[i].OnStreamHrs <= 0)
                {
                    return true;
                }
            }

            if (mode == ModeCurrent && upTo.Count >= 2)
            {
                var last = upTo[^1];
                var prev = upTo[^2];
                if (prev.OnStreamHrs > 0 && last.OnStreamHrs < prev.OnStreamHrs * ShutdownMonthHrsRatio)
                {
                    return true;
                }
            }

            return false;
        }

        private static double DailyRate(double volume, double onStreamHrs)
        {
            if (onStreamHrs < MinRateOnStreamHrs)
            {
                return 0.0;
            }

            var days = onStreamHrs / 24.0;
            return days > 0 ? volume / days : 0.0;
        }

        /// <summary>
        /// Верхняя граница прогнозной обводнённости на шаге прогноза. Пока фактическая обводнённость
        /// ниже <see cref="BaseWaterCutCeiling"/>, вода растёт не выше 92 % (защита от взрыва
        /// q_w = q_o·wc/(1−wc)); если она уже выше — допускается плавный рост
        /// <see cref="MaxWaterCutRisePerMonth"/> в месяц, но не выше <see cref="ForecastFeatures.WaterCutClipMax"/>.
        /// </summary>
        private static double WaterCutCeiling(double lastWaterCut, int step)
        {
            var ceiling = Math.Max(BaseWaterCutCeiling, lastWaterCut + MaxWaterCutRisePerMonth * step);
            return Math.Min(ceiling, ForecastFeatures.WaterCutClipMax);
        }

        /// <summary>
        /// Суточный дебит точки: явный (сумма дебитов скважин для месторождения) либо
        /// восстановленный из валового объёма и времени работы (одиночная скважина).
        /// </summary>
        private static double EffectiveOilRate(MonthlyPoint p) =>
            double.IsNaN(p.OilRate) ? DailyRate(p.Oil, p.OnStreamHrs) : p.OilRate;

        /// <inheritdoc cref="EffectiveOilRate"/>
        private static double EffectiveWaterRate(MonthlyPoint p) =>
            double.IsNaN(p.WaterRate) ? DailyRate(p.Water, p.OnStreamHrs) : p.WaterRate;

        private static ForecastPointDto ToRatePoint(MonthlyPoint p) => new()
        {
            Year = p.Year,
            Month = p.Month,
            Oil = EffectiveOilRate(p),
            Water = EffectiveWaterRate(p)
        };

        private static List<ForecastPointDto> ZeroForecast((int Year, int Month) cutoff, int count)
        {
            var result = new List<ForecastPointDto>(count);
            var (year, month) = cutoff;
            for (var i = 0; i < count; i++)
            {
                (year, month) = NextMonth(year, month);
                result.Add(new ForecastPointDto { Year = year, Month = month, Oil = 0, Water = 0 });
            }

            return result;
        }

        /// <summary>Суммирует по индексу (месяцу) прогнозные ряды нескольких скважин.</summary>
        private static List<ForecastPointDto> SumForecasts(
            List<List<ForecastPointDto>> parts, (int Year, int Month) cutoff, int count)
        {
            var oil = new double[count];
            var water = new double[count];
            foreach (var part in parts)
            {
                for (var i = 0; i < part.Count && i < count; i++)
                {
                    oil[i] += part[i].Oil;
                    water[i] += part[i].Water;
                }
            }

            var result = new List<ForecastPointDto>(count);
            var (year, month) = cutoff;
            for (var i = 0; i < count; i++)
            {
                (year, month) = NextMonth(year, month);
                result.Add(new ForecastPointDto { Year = year, Month = month, Oil = oil[i], Water = water[i] });
            }

            return result;
        }

        /// <summary>
        /// Суммирует помесячные ряды нескольких скважин по (год, месяц). Валовая нефть/вода и часы
        /// складываются для накоплений и Арпса, а суточные дебиты складываются отдельно: дебит
        /// месторождения — это Σqᵢ по работающим скважинам, а не Σнефть/(Σчасов/24), иначе знаменатель
        /// растёт в число одновременно работающих скважин и «факт» поля падает в разы.
        /// </summary>
        private static List<MonthlyPoint> AggregateSeries(IEnumerable<List<MonthlyPoint>> series)
        {
            var map = new Dictionary<(int Year, int Month), (double Oil, double Water, double Hrs, double OilRate, double WaterRate)>();
            foreach (var s in series)
            {
                foreach (var p in s)
                {
                    var key = (p.Year, p.Month);
                    var cur = map.TryGetValue(key, out var v) ? v : default;
                    map[key] = (
                        cur.Oil + p.Oil,
                        cur.Water + p.Water,
                        cur.Hrs + p.OnStreamHrs,
                        cur.OilRate + EffectiveOilRate(p),
                        cur.WaterRate + EffectiveWaterRate(p));
                }
            }

            return map
                .OrderBy(kv => kv.Key.Year)
                .ThenBy(kv => kv.Key.Month)
                .Select(kv => new MonthlyPoint(
                    kv.Key.Year,
                    kv.Key.Month,
                    kv.Value.Oil,
                    kv.Value.Water,
                    kv.Value.Hrs,
                    kv.Value.OilRate,
                    kv.Value.WaterRate))
                .ToList();
        }

        private static (List<MonthlyPoint> UpTo, List<MonthlyPoint> After) SplitAt(
            List<MonthlyPoint> series, (int Year, int Month) cutoff)
        {
            var upTo = new List<MonthlyPoint>();
            var after = new List<MonthlyPoint>();
            foreach (var p in series)
            {
                (Compare(p, cutoff) <= 0 ? upTo : after).Add(p);
            }

            return (upTo, after);
        }

        /// <summary>Отсечка истории: явная дата или авто по режиму (retro/current).</summary>
        private static (int Year, int Month) ResolveCutoff(
            List<MonthlyPoint> series, string mode, string? cutoffDate)
        {
            if (TryParseCutoff(cutoffDate, out var explicitCutoff))
            {
                return explicitCutoff;
            }

            if (series.Count == 0)
            {
                return (0, 0);
            }

            var last = series[^1];
            if (mode == ModeCurrent)
            {
                return (last.Year, last.Month);
            }

            // Ретропрогноз: отсечка на 6 месяцев раньше последнего активного месяца работы.
            var c = AddMonths(LastActiveMonth(series), -Horizon);
            var first = series[0];
            return Compare(c, (first.Year, first.Month)) < 0 ? (first.Year, first.Month) : c;
        }

        private static int Compare(MonthlyPoint p, (int Year, int Month) ym) =>
            p.Year != ym.Year ? p.Year.CompareTo(ym.Year) : p.Month.CompareTo(ym.Month);

        private static int Compare((int Year, int Month) a, (int Year, int Month) b) =>
            a.Year != b.Year ? a.Year.CompareTo(b.Year) : a.Month.CompareTo(b.Month);

        private static bool TryParseCutoff(string? cutoffDate, out (int Year, int Month) cutoff)
        {
            cutoff = default;
            if (string.IsNullOrWhiteSpace(cutoffDate))
            {
                return false;
            }

            if (DateTime.TryParseExact(
                    cutoffDate.Trim(),
                    "yyyy-MM",
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None,
                    out var dt))
            {
                cutoff = (dt.Year, dt.Month);
                return true;
            }

            return false;
        }

        private static (int Year, int Month) LastActiveMonth(List<MonthlyPoint> series)
        {
            for (var i = series.Count - 1; i >= 0; i--)
            {
                if (series[i].Oil > 0)
                {
                    return (series[i].Year, series[i].Month);
                }
            }

            var last = series[^1];
            return (last.Year, last.Month);
        }

        private static (int Year, int Month) AddMonths((int Year, int Month) ym, int delta)
        {
            var dt = new DateTime(ym.Year, ym.Month, 1).AddMonths(delta);
            return (dt.Year, dt.Month);
        }

        private static List<MonthlyPoint> BuildSeries(IEnumerable<MonthlyProduction> monthly) =>
            monthly
                .OrderBy(m => m.Year)
                .ThenBy(m => m.Month)
                .Select(m => new MonthlyPoint(m.Year, m.Month, m.OilVolSum, m.WaterVolSum, m.OnStreamHrsSum))
                .ToList();

        private static bool IsProducer(Well well) =>
            string.Equals(well.Type, "OP", StringComparison.OrdinalIgnoreCase);

        private static (int Year, int Month) NextMonth(int year, int month) =>
            month == 12 ? (year + 1, 1) : (year, month + 1);

        private static ArpsWorDto MapArps(
            ArpsWorResult arps,
            List<ArpsWorPointDto> series,
            List<ForecastPointDto> validation,
            bool isStopped,
            List<MonthlyPoint> upTo)
        {
            var arpsWindow = arps.ArpsWindow;
            return new ArpsWorDto
            {
                TrendAvailable = arps.TrendAvailable,
                Arps = arps.Arps is null ? null : new ArpsParametersDto
                {
                    Qi = arps.Arps.Qi,
                    DiMonthly = arps.Arps.DiMonthly,
                    DiAnnual = arps.Arps.DiAnnual,
                    DiAnnualPct = arps.Arps.DiAnnualPct,
                    B = arps.Arps.B
                },
                Wor = arps.Wor is null ? null : new WorParametersDto
                {
                    InterceptA = arps.Wor.InterceptA,
                    SlopeB = arps.Wor.SlopeB,
                    EconomicWaterCut = arps.Wor.EconomicWaterCut,
                    RSquared = arps.Wor.RSquared,
                    TrendStartCumOil = arps.Wor.TrendStartCumOil,
                    TrendEndCumOil = arps.Wor.TrendEndCumOil,
                    TrendMonths = arps.Wor.TrendMonths
                },
                RemainingReserves = isStopped ? 0 : arps.RemainingReserves,
                CumOilAtCutoff = arps.CumOilAtCutoff,
                EconomicCumOil = isStopped ? arps.CumOilAtCutoff : arps.EconomicCumOil,
                EconomicLimitByWaterCut = !isStopped && arps.EconomicLimitByWaterCut,
                ArpsWindowStart = arpsWindow is { } aw ? MonthKey(upTo, aw.StartIndex) : null,
                ArpsWindowEnd = arpsWindow is { } aw2 ? MonthKey(upTo, aw2.EndIndex) : null,
                ArpsWindowMonths = arpsWindow is { } aw3 ? aw3.EndIndex - aw3.StartIndex + 1 : 0,
                EconomicLimit = !isStopped && arps.EconomicLimit is { } el
                    ? new ForecastBoundaryDto { Year = el.Year, Month = el.Month }
                    : null,
                Series = series,
                Accuracy = isStopped
                    ? null
                    : ComputeAccuracy(series.Select(p => (p.Year, p.Month, p.OilRate)), validation)
            };
        }

        private static WorChartDto MapWorChart(ArpsWorResult arps, List<MonthlyPoint> upTo)
        {
            var worWindow = arps.WorWindow;
            return new WorChartDto
            {
                Actual = arps.WorSamples
                    .Select(s => new WorActualPointDto
                    {
                        Year = s.Year,
                        Month = s.Month,
                        CumOil = s.CumOil,
                        Wor = s.Wor
                    })
                    .ToList(),
                InterceptA = arps.Wor?.InterceptA,
                SlopeB = arps.Wor?.SlopeB,
                EconomicWaterCut = arps.Wor?.EconomicWaterCut ?? ArpsWorCalculator.EconomicWaterCut,
                EconomicCumOil = arps.EconomicCumOil,
                TrendStartCumOil = arps.Wor?.TrendStartCumOil,
                TrendEndCumOil = arps.Wor?.TrendEndCumOil,
                TrendStartMonth = worWindow is { } ww ? MonthKey(upTo, ww.StartIndex) : null,
                TrendEndMonth = worWindow is { } ww2 ? MonthKey(upTo, ww2.EndIndex) : null,
                RSquared = arps.Wor?.RSquared,
                TrendMonths = arps.Wor?.TrendMonths ?? 0
            };
        }

        /// <summary>Месяц ряда в формате "yyyy-MM" по индексу; null вне диапазона.</summary>
        private static string? MonthKey(List<MonthlyPoint> series, int index) =>
            index >= 0 && index < series.Count ? $"{series[index].Year:D4}-{series[index].Month:D2}" : null;

        /// <summary>
        /// MAE/MAPE прогноза суточного дебита нефти на валидационном окне (ретропрогноз).
        /// MAPE считается только по месяцам с фактическим дебитом ≥ <see cref="MapeMinRate"/>
        /// (защита от деления на ~0 после остановки).
        /// </summary>
        private static ModelAccuracyDto? ComputeAccuracy(
            IEnumerable<(int Year, int Month, double Value)> forecast, List<ForecastPointDto> actual)
        {
            var map = new Dictionary<(int Year, int Month), double>();
            foreach (var f in forecast)
            {
                map[(f.Year, f.Month)] = f.Value;
            }

            if (map.Count == 0 || actual.Count == 0)
            {
                return null;
            }

            double sumAbs = 0, sumPct = 0;
            var maeN = 0;
            var mapeN = 0;
            foreach (var a in actual)
            {
                if (!map.TryGetValue((a.Year, a.Month), out var pred))
                {
                    continue;
                }

                var diff = Math.Abs(pred - a.Oil);
                sumAbs += diff;
                maeN++;
                if (a.Oil >= MapeMinRate)
                {
                    sumPct += diff / a.Oil;
                    mapeN++;
                }
            }

            if (maeN == 0)
            {
                return null;
            }

            return new ModelAccuracyDto
            {
                Mae = Math.Round(sumAbs / maeN, 3),
                Mape = mapeN > 0 ? Math.Round(sumPct / mapeN * 100.0, 2) : null
            };
        }

        private ForecastMetricsDto MapMetrics() => new()
        {
            OilMae = _metrics.OilMae,
            OilMape = _metrics.OilMape,
            WaterCutMae = _metrics.WaterCutMae,
            WaterCutMape = _metrics.WaterCutMape
        };

        /// <summary>
        /// Помесячная точка ряда. Для одиночной скважины <paramref name="OilRate"/>/<paramref name="WaterRate"/>
        /// не заданы (NaN) и дебит восстанавливается из валового объёма и часов работы. Для агрегата
        /// месторождения они заданы явно — суммой суточных дебитов скважин.
        /// </summary>
        private readonly record struct MonthlyPoint(
            int Year,
            int Month,
            double Oil,
            double Water,
            double OnStreamHrs,
            double OilRate = double.NaN,
            double WaterRate = double.NaN);
    }
}

