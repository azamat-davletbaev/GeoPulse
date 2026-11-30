namespace GeoPulse.WebAPI.Forecast
{
    /// <summary>
    /// Помесячный факт для детерминированного расчёта (нефть/вода — валовые м³, время работы — часы).
    /// </summary>
    /// <remarks>
    /// <c>OilRate</c>/<c>WaterRate</c> задаются явно, когда ряд агрегирован по месторождению: суммарный
    /// суточный дебит поля — это сумма дебитов скважин, и его нельзя получить делением валового объёма
    /// на суммарные часы работы (делитель вырос бы в число одновременно работающих скважин). Валовые
    /// объёмы остаются настоящими — они нужны для накопленной добычи и характеристики вытеснения.
    /// Если <c>WaterRate</c> не задан, текущий ВНФ берётся из объёма воды и времени работы.
    /// </remarks>
    public readonly record struct WellMonth(
        int Year,
        int Month,
        double Oil,
        double Water,
        double OnStreamHrs,
        double? OilRate = null,
        double? WaterRate = null);

    /// <summary>Параметры кривой падения Арпса (DCA). DiMonthly — мес⁻¹, DiAnnual — год⁻¹, DiAnnualPct — эффективное годовое, %.</summary>
    public sealed record ArpsParameters(double Qi, double DiMonthly, double DiAnnual, double DiAnnualPct, double B);

    /// <summary>
    /// Параметры характеристики вытеснения ln(ВНФ) = A + B·Qн.нак (метод Назарова–Сипачёва).
    /// ВНФ — текущий (q_в/q_н), Qн.нак — накопленная нефть, м³. Свободный член A заякорен на дату
    /// отсечки: прогнозный ВНФ в последнем фактическом месяце совпадает с фактическим.
    /// TrendStartCumOil/TrendEndCumOil — границы выбранного прямолинейного участка тренда, м³.
    /// </summary>
    public sealed record WorParameters(
        double InterceptA,
        double SlopeB,
        double EconomicWaterCut,
        double RSquared,
        double TrendStartCumOil,
        double TrendEndCumOil,
        int TrendMonths);

    /// <summary>Точка прогноза по Арпс+ВНФ (дебиты — м³/сут, накопления — м³, обводнённость — доли).</summary>
    public sealed record ArpsWorPoint(
        int Year, int Month, double OilRate, double WaterRate, double WaterCut, double CumOil, double CumWater);

    /// <summary>
    /// Фактическая точка ВНФ для полулогарифмического графика: накопленная нефть м³, текущий ВНФ
    /// (безразм.) и месяц — по месяцу интерфейс сопоставляет точку с ползунком выбора участка тренда.
    /// </summary>
    public sealed record WorSample(double CumOil, double Wor, int Year, int Month);

    /// <summary>Месяц события (граница прогноза, экономический предел и т.п.).</summary>
    public readonly record struct ForecastBoundary(int Year, int Month);

    /// <summary>
    /// Окно истории (индексы ряда включительно) для подбора участка тренда: окно аппроксимации
    /// Арпса или участок прямолинейного тренда ВНФ. Задаётся интерфейсом с ползунков.
    /// </summary>
    public readonly record struct TrendWindow(int StartIndex, int EndIndex);

    /// <summary>Результат детерминированного расчёта Арпс + ВНФ.</summary>
    public sealed record ArpsWorResult
    {
        /// <summary>Достаточно стабильных данных для подбора трендов.</summary>
        public bool TrendAvailable { get; init; }

        /// <summary>Параметры кривой падения Арпса (null, если тренд недоступен).</summary>
        public ArpsParameters? Arps { get; init; }

        /// <summary>Параметры характеристики вытеснения по ВНФ.</summary>
        public WorParameters? Wor { get; init; }

        /// <summary>Остаточные извлекаемые запасы (ОИЗ) до экономического предела, м³.</summary>
        public double? RemainingReserves { get; init; }

        /// <summary>Месяц достижения экономического предела рентабельности.</summary>
        public ForecastBoundary? EconomicLimit { get; init; }

        /// <summary>Экономический предел наступил по обводнённости 98% (иначе — по дебиту 5 м³/сут).</summary>
        public bool EconomicLimitByWaterCut { get; init; }

        /// <summary>Прогнозная серия Арпс+ВНФ (дебиты м³/сут).</summary>
        public IReadOnlyList<ArpsWorPoint> Series { get; init; } = Array.Empty<ArpsWorPoint>();

        /// <summary>Фактические точки ВНФ (накопленная нефть → ВНФ) для полулогарифмического графика.</summary>
        public IReadOnlyList<WorSample> WorSamples { get; init; } = Array.Empty<WorSample>();

        /// <summary>Накопленная нефть на дату отсечки истории (сумма по всем активным скважинам), м³.</summary>
        public double CumOilAtCutoff { get; init; }

        /// <summary>Накопленная вода на дату отсечки истории, м³.</summary>
        public double CumWaterAtCutoff { get; init; }

        /// <summary>
        /// Накопленная нефть в точке экономического предела: CumOilAtCutoff + RemainingReserves, м³.
        /// Именно эта точка рисуется на графике ВНФ как пересечение тренда с пределом.
        /// </summary>
        public double? EconomicCumOil { get; init; }

        /// <summary>
        /// Фактически использованное окно аппроксимации Арпса (индексы истории включительно).
        /// Заполняется и при автоподборе — по нему ползунок на графике встаёт на авто-выбор.
        /// </summary>
        public TrendWindow? ArpsWindow { get; init; }

        /// <summary>
        /// Фактически использованный участок тренда ВНФ (индексы истории включительно).
        /// Заполняется и при автоподборе — по нему ползунок на графике встаёт на авто-выбор.
        /// </summary>
        public TrendWindow? WorWindow { get; init; }
    }

    /// <summary>
    /// Детерминированный расчёт по классическим промысловым методикам: кривая падения Арпса (DCA)
    /// и характеристика вытеснения по водонефтяному фактору (ВНФ / WOR, метод Назарова–Сипачёва).
    /// Чистые функции без состояния — покрываются юнит-тестами на синтетических рядах.
    /// </summary>
    public static class ArpsWorCalculator
    {
        /// <summary>Минимальный рентабельный дебит нефти, м³/сут.</summary>
        public const double MinEconomicRate = 5.0;

        /// <summary>Предел рентабельности по обводнённости (доли).</summary>
        public const double EconomicWaterCut = 0.98;

        /// <summary>Месяц считается стабильным (без ПРС/остановок), если отработано не менее 500 ч.</summary>
        public const double MinOnStreamHrs = 500.0;

        /// <summary>Порог времени работы, ниже которого суточный дебит не считается (месяц считается простоя).</summary>
        public const double MinRateOnStreamHrs = 120.0;

        /// <summary>Минимум стабильных месяцев для подбора тренда.</summary>
        public const int MinStableMonths = 8;

        /// <summary>Максимум месяцев стабильного участка тренда.</summary>
        public const int MaxStableMonths = 12;

        /// <summary>Минимальная длина окна автоподбора прямолинейного участка тренда ВНФ, месяцев.</summary>
        public const int MinWorTrendMonths = 8;

        /// <summary>Максимальная длина окна автоподбора прямолинейного участка тренда ВНФ, месяцев.</summary>
        public const int MaxWorTrendMonths = 36;

        /// <summary>Шаг перебора длины окна тренда ВНФ, месяцев.</summary>
        public const int WorTrendStepMonths = 2;

        /// <summary>Верхняя граница показателя степени b гиперболической кривой Арпса.</summary>
        public const double MaxB = 0.8;

        /// <summary>Горизонт отображения прогноза, месяцев.</summary>
        public const int MaxForecastMonths = 36;

        /// <summary>Максимум шагов интегрирования ОИЗ (защита от бесконечного цикла).</summary>
        public const int MaxEconomicMonths = 600;

        private const double Eps = 1e-9;
        private const double MinDi = 1e-4;

        /// <summary>
        /// Рассчитывает Арпс + ВНФ по хронологическому помесячному ряду и прогнозирует
        /// дебиты до экономического предела (обводнённость 98% или 5 м³/сут).
        /// </summary>
        /// <param name="history">Ряд по возрастанию года/месяца.</param>
        /// <param name="horizon">Горизонт серии прогноза для отображения, месяцев.</param>
        /// <param name="arpsWindow">
        /// Явное окно аппроксимации Арпса (индексы истории) с ползунка; null — автоподбор
        /// стабильного участка. Если в окне меньше трёх пригодных месяцев, берётся автоподбор.
        /// </param>
        /// <param name="worWindow">
        /// Явный участок тренда ВНФ (индексы истории) с ползунка; null — автоподбор по максимуму R².
        /// </param>
        public static ArpsWorResult Calculate(
            IReadOnlyList<WellMonth> history,
            int horizon = MaxForecastMonths,
            TrendWindow? arpsWindow = null,
            TrendWindow? worWindow = null)
        {
            if (history is null || history.Count < 3)
            {
                return new ArpsWorResult { TrendAvailable = false };
            }

            var n = history.Count;
            var t = new int[n];
            var qOil = new double[n];
            var qWater = new double[n];
            var cumOil = new double[n];
            var cumWater = new double[n];
            double co = 0, cw = 0;
            var y0 = history[0].Year;
            var m0 = history[0].Month;

            for (var i = 0; i < n; i++)
            {
                var h = history[i];
                t[i] = (h.Year - y0) * 12 + (h.Month - m0);
                co += h.Oil;
                cw += h.Water;
                cumOil[i] = co;
                cumWater[i] = cw;

                var days = h.OnStreamHrs / 24.0;
                if (h.OilRate is { } explicitRate)
                {
                    // Агрегированный ряд месторождения: дебит — сумма суточных дебитов скважин.
                    qOil[i] = explicitRate > 0 ? explicitRate : 0;
                }
                else if (h.OnStreamHrs >= MinRateOnStreamHrs && days > Eps && h.Oil > 0)
                {
                    qOil[i] = h.Oil / days;
                }

                if (h.WaterRate is { } explicitWaterRate)
                {
                    // Агрегат месторождения: вода — сумма суточных дебитов скважин.
                    qWater[i] = explicitWaterRate > 0 ? explicitWaterRate : 0;
                }
                else if (h.OnStreamHrs >= MinRateOnStreamHrs && days > Eps && h.Water > 0)
                {
                    qWater[i] = h.Water / days;
                }
            }

            // Фактические точки текущего ВНФ (q_в/q_н) по всей истории — для полулогарифмического
            // графика характеристики вытеснения: ордината — текущий ВНФ, абсцисса — накопленная нефть.
            var samples = new List<WorSample>();
            for (var i = 0; i < n; i++)
            {
                if (cumOil[i] > Eps && qOil[i] > Eps && qWater[i] > Eps)
                {
                    samples.Add(new WorSample(cumOil[i], qWater[i] / qOil[i], history[i].Year, history[i].Month));
                }
            }

            // Стабильный участок тренда: последние 8–12 месяцев без провалов либо явное окно с ползунка.
            var win = SelectTrendWindow(history, qOil, n, arpsWindow);
            if (win.Count < 3)
            {
                return new ArpsWorResult
                {
                    TrendAvailable = false,
                    WorSamples = samples,
                    CumOilAtCutoff = Math.Round(cumOil[n - 1], 2),
                    CumWaterAtCutoff = Math.Round(cumWater[n - 1], 2)
                };
            }

            // --- Характеристика вытеснения: ln(ВНФ) = A + B·Qн.нак на оптимальном прямолинейном участке ---
            // Ордината — текущий ВНФ (q_в/q_н): именно он должен быть непрерывен на границе прогноза.
            var trend = SelectWorTrend(cumOil, qOil, qWater, n, worWindow);
            double bWor;
            double rSquared;
            double trendStartCumOil;
            double trendEndCumOil;
            int trendMonths;
            double fallbackA;
            TrendWindow? worWindowUsed;
            if (trend is not null)
            {
                bWor = trend.SlopeB;
                rSquared = trend.RSquared;
                trendStartCumOil = cumOil[trend.StartIndex];
                trendEndCumOil = cumOil[trend.EndIndex];
                trendMonths = trend.Months;
                fallbackA = trend.InterceptA;
                worWindowUsed = new TrendWindow(trend.StartIndex, trend.EndIndex);
            }
            else
            {
                // Резерв: постоянный текущий ВНФ (прямолинейного участка с B > 0 не нашлось).
                bWor = 0;
                rSquared = 0;
                trendStartCumOil = cumOil[n - 1];
                trendEndCumOil = cumOil[n - 1];
                trendMonths = 0;
                fallbackA = Math.Log(cumOil[n - 1] > Eps ? Math.Max(cumWater[n - 1] / cumOil[n - 1], 1e-3) : 1e-3);
                worWindowUsed = new TrendWindow(n - 1, n - 1);
            }

            // Якорение на дату отсечки: свободный член сдвигается так, чтобы прогнозный ВНФ в последнем
            // фактическом месяце совпадал с фактическим текущим ВНФ (A = ln(ВНФ) − B·Qн.нак), наклон B
            // сохраняется от оптимального тренда. Без этого линия ВНФ, построенная по накопленному
            // отношению, даёт вертикальный провал воды на первом шаге прогноза.
            var a = AnchorIntercept(cumOil, qOil, qWater, n, bWor, fallbackA);

            // --- Кривая падения Арпса: q(t) = qi / (1 + b·Di·t)^(1/b) ---
            var tWin = new List<double>();
            var qWin = new List<double>();
            foreach (var i in win)
            {
                tWin.Add(t[i]);
                qWin.Add(qOil[i]);
            }

            var (qi, di, bExp) = FitArps(tWin, qWin);

            // Якорение: кривая проходит через последний фактический дебит (плавный переход факт→прогноз).
            var anchorIdx = n - 1;
            while (anchorIdx > 0 && qOil[anchorIdx] <= 0)
            {
                anchorIdx--;
            }
            if (qOil[anchorIdx] > 0)
            {
                var curveAtAnchor = ArpsAt(qi, di, bExp, t[anchorIdx]);
                if (curveAtAnchor > Eps)
                {
                    qi *= qOil[anchorIdx] / curveAtAnchor;
                }
            }

            var annualPct = (1.0 - ArpsAt(1.0, di, bExp, 12)) * 100.0;
            var arps = new ArpsParameters(
                Math.Round(qi, 4),
                Math.Round(di, 6),
                Math.Round(di * 12.0, 4),
                Math.Round(annualPct, 2),
                Math.Round(bExp, 4));
            var wor = new WorParameters(
                Math.Round(a, 6),
                Math.Round(bWor, 12),
                EconomicWaterCut,
                Math.Round(rSquared, 4),
                Math.Round(trendStartCumOil, 2),
                Math.Round(trendEndCumOil, 2),
                trendMonths);

            // --- Прогноз до экономического предела (обводнённость 98% или 5 м³/сут) ---
            var last = history[n - 1];
            var cumOilRunning = cumOil[n - 1];
            var cumWaterRunning = cumWater[n - 1];
            var tBase = t[n - 1];
            var series = new List<ArpsWorPoint>();
            double remaining = 0;
            ForecastBoundary? economicLimit = null;
            var limitByWaterCut = false;
            var (y, m) = (last.Year, last.Month);

            for (var k = 1; k <= MaxEconomicMonths; k++)
            {
                (y, m) = NextMonth(y, m);
                var days = DateTime.DaysInMonth(y, m);
                var qo = ArpsAt(qi, di, bExp, tBase + k);
                if (qo < 0)
                {
                    qo = 0;
                }

                cumOilRunning += qo * days;
                // Текущий ВНФ по характеристике, заякоренной на отсечке: на первом шаге он совпадает
                // с фактическим и далее растёт с накопленной нефтью.
                // Защита от переполнения exp при большом накопленном объёме: WOR → ∞ означает предел.
                var exponent = a + bWor * cumOilRunning;
                var worNow = exponent > 20.0 ? 1e9 : Math.Exp(exponent);
                var wc = worNow / (1.0 + worNow);
                if (wc > EconomicWaterCut)
                {
                    wc = EconomicWaterCut;
                }

                var qw = qo * (wc / (1.0 - wc));
                cumWaterRunning += qw * days;
                remaining += qo * days;

                if (series.Count < horizon)
                {
                    series.Add(new ArpsWorPoint(y, m, qo, qw, wc, cumOilRunning, cumWaterRunning));
                }

                if (wc >= EconomicWaterCut - 1e-9)
                {
                    economicLimit = new ForecastBoundary(y, m);
                    limitByWaterCut = true;
                    break;
                }

                if (qo <= MinEconomicRate)
                {
                    economicLimit = new ForecastBoundary(y, m);
                    break;
                }
            }

            // ОИЗ и точка предела считаются от одной величины: накопленная нефть на отсечке
            // плюс просуммированная до предела добыча. Карточка и график ВНФ совпадают.
            var cumOilAtCutoff = Math.Round(cumOil[n - 1], 2);
            var reserves = Math.Round(remaining, 2);

            return new ArpsWorResult
            {
                TrendAvailable = true,
                Arps = arps,
                Wor = wor,
                RemainingReserves = reserves,
                EconomicLimit = economicLimit,
                EconomicLimitByWaterCut = limitByWaterCut,
                Series = series,
                WorSamples = samples,
                CumOilAtCutoff = cumOilAtCutoff,
                CumWaterAtCutoff = Math.Round(cumWater[n - 1], 2),
                EconomicCumOil = Math.Round(cumOilAtCutoff + reserves, 2),
                ArpsWindow = new TrendWindow(win[0], win[^1]),
                WorWindow = worWindowUsed
            };
        }

        /// <summary>Границы окна, приведённые к диапазону ряда и упорядоченные по возрастанию.</summary>
        private static (int From, int To) ClampWindow(TrendWindow window, int n)
        {
            var from = Math.Clamp(Math.Min(window.StartIndex, window.EndIndex), 0, n - 1);
            var to = Math.Clamp(Math.Max(window.StartIndex, window.EndIndex), 0, n - 1);
            return (from, to);
        }

        /// <summary>
        /// Выбирает участок аппроксимации Арпса. Без явного окна — последний непрерывный блок месяцев с
        /// on_stream_hrs ≥ 500 (до <see cref="MaxStableMonths"/>); если блок короче 3, берутся последние
        /// до 12 стабильных месяцев с пропусками (для устойчивости). С явным окном (ползунок) берутся все
        /// стабильные месяцы внутри него; если их меньше трёх, окно вырождено — откат к автоподбору.
        /// </summary>
        private static List<int> SelectTrendWindow(
            IReadOnlyList<WellMonth> history, double[] qOil, int n, TrendWindow? window)
        {
            if (window is { } explicitWindow)
            {
                var (from, to) = ClampWindow(explicitWindow, n);
                var picked = new List<int>();
                for (var i = from; i <= to; i++)
                {
                    if (history[i].OnStreamHrs >= MinOnStreamHrs && history[i].Oil > 0 && qOil[i] > 0)
                    {
                        picked.Add(i);
                    }
                }

                if (picked.Count >= 3)
                {
                    return picked;
                }
            }

            var win = new List<int>();
            for (var i = n - 1; i >= 0 && win.Count < MaxStableMonths; i--)
            {
                if (history[i].OnStreamHrs >= MinOnStreamHrs && history[i].Oil > 0 && qOil[i] > 0)
                {
                    if (win.Count == 0 || win[^1] == i + 1)
                    {
                        win.Add(i);
                    }
                    else
                    {
                        break; // разрыв — первая (непрерывная) попытка окончена
                    }
                }
                else
                {
                    break;
                }
            }

            if (win.Count < 3)
            {
                win.Clear();
                for (var i = n - 1; i >= 0 && win.Count < MaxStableMonths; i--)
                {
                    if (history[i].OnStreamHrs >= MinOnStreamHrs && history[i].Oil > 0 && qOil[i] > 0)
                    {
                        win.Add(i);
                    }
                }
            }

            win.Reverse();
            return win;
        }

        /// <summary>
        /// Прямолинейный участок тренда ВНФ: индексы границ, параметры МНК и коэффициент детерминации.
        /// </summary>
        private sealed record WorTrendFit(
            double InterceptA, double SlopeB, double RSquared, int StartIndex, int EndIndex, int Months);

        /// <summary>
        /// Выбор прямолинейного участка тренда ln(ВНФ) = A + B·Qн.нак.
        /// Ордината — текущий ВНФ месяца (q_в/q_н), абсцисса — накопленная нефть: характеристика
        /// вытеснения связывает текущий ВНФ с выработкой, поэтому накопленное отношение Q_в.нак/Q_н.нак
        /// здесь не используется (оно занижает уровень на порядок и даёт провал воды на прогнозе).
        /// С явным окном (ползунок) регрессия строится ровно по активным месяцам внутри него — наклон
        /// и R² возвращаются как есть, даже если ВНФ на выбранном участке не растёт. Без окна
        /// перебираются последние окна длиной от <see cref="MinWorTrendMonths"/> до
        /// <see cref="MaxWorTrendMonths"/> с шагом <see cref="WorTrendStepMonths"/> и берётся окно
        /// с максимальным R² при физичном наклоне B &gt; 0.
        /// </summary>
        private static WorTrendFit? SelectWorTrend(
            IReadOnlyList<double> cumOil,
            IReadOnlyList<double> qOil,
            IReadOnlyList<double> qWater,
            int n,
            TrendWindow? window)
        {
            // Активный месяц — месяц с добычей нефти и воды (текущий ВНФ определён).
            var active = new List<int>();
            for (var i = 0; i < n; i++)
            {
                if (cumOil[i] > Eps && qOil[i] > Eps && qWater[i] > Eps)
                {
                    active.Add(i);
                }
            }

            if (active.Count < 3)
            {
                return null;
            }

            // Явный участок с ползунка: регрессия ровно по выбранным точкам.
            if (window is { } explicitWindow)
            {
                var (from, to) = ClampWindow(explicitWindow, n);
                var picked = new List<int>();
                foreach (var i in active)
                {
                    if (i >= from && i <= to)
                    {
                        picked.Add(i);
                    }
                }

                if (picked.Count >= 3)
                {
                    var xs = new double[picked.Count];
                    var ys = new double[picked.Count];
                    for (var k = 0; k < picked.Count; k++)
                    {
                        xs[k] = cumOil[picked[k]];
                        ys[k] = Math.Log(qWater[picked[k]] / qOil[picked[k]]);
                    }

                    var (slope, intercept) = FitLine(xs, ys);
                    return new WorTrendFit(
                        intercept, slope, RSquared(xs, ys, slope, intercept), picked[0], picked[^1], picked.Count);
                }
            }

            WorTrendFit? best = null;
            for (var len = MinWorTrendMonths; len <= MaxWorTrendMonths; len += WorTrendStepMonths)
            {
                if (active.Count < len)
                {
                    break;
                }

                var start = active.Count - len;
                var xs = new double[len];
                var ys = new double[len];
                for (var k = 0; k < len; k++)
                {
                    var idx = active[start + k];
                    xs[k] = cumOil[idx];
                    ys[k] = Math.Log(qWater[idx] / qOil[idx]);
                }

                var (slope, intercept) = FitLine(xs, ys);
                if (!(slope > 0))
                {
                    continue; // рост ВНФ с выработкой — обязательное физическое условие
                }

                var r2 = RSquared(xs, ys, slope, intercept);
                if (best is null || r2 > best.RSquared)
                {
                    best = new WorTrendFit(intercept, slope, r2, active[start], active[^1], len);
                }
            }

            if (best is not null)
            {
                return best;
            }

            // Резерв: ни одно окно 8–36 месяцев не дало B > 0 — берём всю активную историю как есть.
            var allX = active.Select(i => cumOil[i]).ToList();
            var allY = active.Select(i => Math.Log(qWater[i] / qOil[i])).ToList();
            var (allSlope, allIntercept) = FitLine(allX, allY);
            return new WorTrendFit(
                allIntercept,
                allSlope,
                RSquared(allX, allY, allSlope, allIntercept),
                active[0],
                active[^1],
                active.Count);
        }

        /// <summary>
        /// Свободный член характеристики вытеснения, заякоренный на дату отсечки:
        /// A = ln(ВНФ_отсечки) − B·Qн.нак_отсечки. ВНФ берётся текущий (q_в/q_н) последнего активного
        /// месяца, поэтому прогноз стартует с фактической обводнённости и дебит воды не скачет вниз.
        /// Наклон B сохраняется от оптимального тренда.
        /// </summary>
        private static double AnchorIntercept(
            IReadOnlyList<double> cumOil,
            IReadOnlyList<double> qOil,
            IReadOnlyList<double> qWater,
            int n,
            double slope,
            double fallbackIntercept)
        {
            for (var i = n - 1; i >= 0; i--)
            {
                if (qOil[i] > Eps && qWater[i] > Eps)
                {
                    return Math.Log(qWater[i] / qOil[i]) - slope * cumOil[i];
                }
            }

            return fallbackIntercept;
        }

        /// <summary>Коэффициент детерминации R² = 1 − SSres/SStot для прямой slope·x + intercept.</summary>
        private static double RSquared(
            IReadOnlyList<double> xs, IReadOnlyList<double> ys, double slope, double intercept)
        {
            var count = ys.Count;
            if (count < 2)
            {
                return 0;
            }

            double mean = 0;
            for (var i = 0; i < count; i++)
            {
                mean += ys[i];
            }

            mean /= count;
            double ssTot = 0, ssRes = 0;
            for (var i = 0; i < count; i++)
            {
                var d = ys[i] - mean;
                ssTot += d * d;
                var e = ys[i] - (slope * xs[i] + intercept);
                ssRes += e * e;
            }

            return ssTot <= Eps ? 0 : Math.Max(0, 1 - ssRes / ssTot);
        }

        /// <summary>
        /// Подбирает параметры Арпса методом поиска по сетке b + МНК.
        /// При фиксированном b линейная регрессия q^(−b) = c0 + c1·t даёт qi = c0^(−1/b), Di = c1/(b·c0).
        /// </summary>
        private static (double Qi, double Di, double B) FitArps(IReadOnlyList<double> t, IReadOnlyList<double> q)
        {
            var bestSse = double.PositiveInfinity;
            double bestQi = 0, bestDi = 0, bestB = 0;
            var found = false;

            for (var b = 0.0; b <= MaxB + 1e-9; b += 0.05)
            {
                double qi, di, sse;
                if (b < 0.001)
                {
                    // Экспоненциальное падение: ln q = ln qi − Di·t.
                    var lnq = new List<double>(q.Count);
                    var valid = true;
                    foreach (var qi0 in q)
                    {
                        if (qi0 <= Eps)
                        {
                            valid = false;
                            break;
                        }

                        lnq.Add(Math.Log(qi0));
                    }

                    if (!valid)
                    {
                        continue;
                    }

                    var (slope, intercept) = FitLine(t, lnq);
                    di = -slope;
                    qi = Math.Exp(intercept);
                    if (!(di > 0) || !double.IsFinite(qi) || qi <= Eps)
                    {
                        continue;
                    }

                    sse = SumSquares(q, k => qi * Math.Exp(-di * t[k]));
                }
                else
                {
                    var yb = new List<double>(q.Count);
                    var valid = true;
                    foreach (var qi0 in q)
                    {
                        if (qi0 <= Eps)
                        {
                            valid = false;
                            break;
                        }

                        yb.Add(Math.Pow(qi0, -b));
                    }

                    if (!valid)
                    {
                        continue;
                    }

                    var (c1, c0) = FitLine(t, yb);
                    if (!(c0 > Eps))
                    {
                        continue;
                    }

                    qi = Math.Pow(c0, -1.0 / b);
                    di = c1 / (b * c0);
                    if (!(di > 0) || !double.IsFinite(qi))
                    {
                        continue;
                    }

                    sse = SumSquares(q, k => qi * Math.Pow(1.0 + b * di * t[k], -1.0 / b));
                }

                if (sse < bestSse)
                {
                    bestSse = sse;
                    bestQi = qi;
                    bestDi = di;
                    bestB = b;
                    found = true;
                }
            }

            if (!found)
            {
                // Плоский ряд или недостаточно точек — минимальное падение.
                bestQi = q.Count > 0 ? q[^1] : 0;
                bestDi = MinDi;
                bestB = 0;
            }

            if (bestDi < MinDi)
            {
                bestDi = MinDi;
            }

            return (bestQi, bestDi, bestB);
        }

        private static double SumSquares(IReadOnlyList<double> q, Func<int, double> predict)
        {
            double sse = 0;
            for (var k = 0; k < q.Count; k++)
            {
                var d = predict(k) - q[k];
                sse += d * d;
            }

            return sse;
        }

        /// <summary>Кривая Арпса в точке t (месяцев от начала тренда).</summary>
        private static double ArpsAt(double qi, double di, double b, int t) =>
            b < 0.001
                ? qi * Math.Exp(-di * t)
                : qi * Math.Pow(1.0 + b * di * t, -1.0 / b);

        /// <summary>МНК-прямая y = slope·x + intercept.</summary>
        private static (double Slope, double Intercept) FitLine(IReadOnlyList<double> xs, IReadOnlyList<double> ys)
        {
            var n = xs.Count;
            if (n < 2)
            {
                return (0, ys.Count > 0 ? ys[0] : 0);
            }

            double sx = 0, sy = 0, sxx = 0, sxy = 0;
            for (var i = 0; i < n; i++)
            {
                var x = xs[i];
                var y = ys[i];
                sx += x;
                sy += y;
                sxx += x * x;
                sxy += x * y;
            }

            var denom = n * sxx - sx * sx;
            if (Math.Abs(denom) < Eps)
            {
                return (0, sy / n);
            }

            var slope = (n * sxy - sx * sy) / denom;
            var intercept = (sy - slope * sx) / n;
            return (slope, intercept);
        }

        private static (int Year, int Month) NextMonth(int year, int month) =>
            month == 12 ? (year + 1, 1) : (year, month + 1);
    }
}
