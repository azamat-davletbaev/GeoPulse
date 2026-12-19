'use strict';

// Страница «Прогноз»: гибридный промышленный расчёт — Арпс+ВНФ и CatBoost+ONNX,
// в среднесуточном дебите (м³/сут). Два графика: динамика добычи с кривыми падения и
// характеристика вытеснения (ВНФ от накопленной нефти). Карточка промысловых показателей.
// Базовые участки тренда выбираются ползунками, как в модулях промыслового анализа:
// окно аппроксимации Арпса на верхнем графике и участок прямолинейного тренда ВНФ на нижнем.
// Пересчёт делает сервер (/api/forecast с arpsStart/arpsEnd и worStart/worEnd) — параметры
// Арпса, ОИЗ, R² и точка экономического предела остаются единственным источником истины.
(function () {
  const {
    fetchJson,
    formatNumber,
    monthKey,
    PALETTE,
    CHART_FONT,
    lineSeries,
    lineChartOption,
    whenFontsReady,
    hexToRgba
  } = window.GeoPulse;

  // Окна участков тренда — необязательные месяцы "yyyy-MM": без них сервер подбирает участок сам.
  const FORECAST_ENDPOINT = (wellId, mode, arpsWindow, worWindow) => {
    const params = new URLSearchParams({ mode });
    if (wellId != null) {
      params.set('wellId', wellId);
    }
    if (arpsWindow) {
      params.set('arpsStart', arpsWindow.start);
      params.set('arpsEnd', arpsWindow.end);
    }
    if (worWindow) {
      params.set('worStart', worWindow.start);
      params.set('worEnd', worWindow.end);
    }
    return `/api/forecast?${params.toString()}`;
  };

  const RATE_AXIS = {
    type: 'value',
    name: 'м³/сут',
    nameTextStyle: { color: PALETTE.muted },
    axisLabel: { color: PALETTE.muted },
    splitLine: { lineStyle: { color: PALETTE.border } }
  };

  const COLORS = {
    arps: PALETTE.gas,        // промышленный эталон
    ml: PALETTE.injection,    // ML-модель
    limit: '#e25555',         // экономический предел
    trend: '#6f9bff',         // тренд ВНФ
    trendPoints: '#ff9f40',   // точки, вошедшие в оптимальный участок тренда
    waterArps: PALETTE.water, // прогноз воды Арпс+ВНФ — в тон фактической воды
    waterMl: '#a9e7f7',       // прогноз воды CatBoost — светлее факта
    valid: PALETTE.muted      // факт (валидация)
  };

  // Ровно 6 месяцев прогноза на верхнем графике (ТЗ). Длинный расчёт Арпса до экономического
  // предела (до 2019+ в режиме «от конца истории») используется только для ОИЗ и точки
  // предела на нижнем графике ВНФ — на верхний график он не попадает.
  const FORECAST_MONTHS = 6;

  const OIL_ARPS = 'Нефть — Арпс+ВНФ (прогноз)';
  const OIL_ML = 'Нефть — CatBoost (прогноз)';
  const WATER_ARPS = 'Вода — Арпс+ВНФ (прогноз)';
  const WATER_ML = 'Вода — CatBoost (прогноз)';

  // Нижний отступ сетки верхнего графика: под осью X (метки годов) и легендой ECharts,
  // которая закреплена по низу. При 54 px подписи годов попадали под легенду.
  const CHART_GRID = { left: 58, right: 22, top: 40, bottom: 82 };

  // Пауза между последним движением ползунка и запросом пересчёта на сервер.
  const WINDOW_DEBOUNCE_MS = 250;

  // Минимальная длина окна участка тренда: регрессия и аппроксимация требуют трёх точек.
  const MIN_WINDOW_POINTS = 3;

  let chartProd;
  let chartWor;
  let wells = [];
  let currentScope = 'field';
  let currentMode = 'retro';
  let loadSeq = 0;
  let windowSeq = 0;
  let windowTimer = null;
  let controlsWired = false;

  // Выбранные участки тренда. Индексы — позиции в массивах месяцев: labels (факт верхнего
  // графика) для окна Арпса и samples (активные точки ВНФ) для участка тренда ВНФ.
  const state = {
    data: null,
    labels: [],
    samples: [],
    autoArps: null,
    autoWor: null,
    arpsRange: null,
    worRange: null,
    arpsManual: false,
    worManual: false
  };

  // Приводит ответ /api/forecast к безопасной структуре; null — контракт не совпал.
  function parseForecast(data) {
    if (data === null || typeof data !== 'object' || !Array.isArray(data.actual) || data.actual.length === 0) {
      return null;
    }
    return {
      actual: data.actual,
      validation: Array.isArray(data.validation) ? data.validation : [],
      boundary: data.boundary || null,
      cutoffDate: data.cutoffDate || null,
      mode: data.mode || 'retro',
      isStopped: Boolean(data.isStopped),
      economicLimitRate: Number(data.economicLimitRate) || 5,
      forecast: Array.isArray(data.forecast) ? data.forecast : [],
      arpsWor: data.arpsWor || {},
      worChart: data.worChart || {},
      mlAccuracy: data.mlAccuracy || null,
      arpsAccuracy: data.arpsAccuracy || null,
      metrics: data.metrics || null
    };
  }

  function lastValue(points, field) {
    if (!Array.isArray(points) || points.length === 0) {
      return null;
    }
    return Number(points[points.length - 1][field]) || 0;
  }

  // Округление в тултипах: дебиты — 2 знака после запятой, проценты — 1 знак.
  function fixed(value, digits) {
    const n = Number(value);
    return Number.isFinite(n) ? n.toFixed(digits === undefined ? 2 : digits) : '—';
  }

  // Первые FORECAST_MONTHS точек прогнозного ряда: на верхнем графике ровно 6 месяцев.
  function forecastWindow(points) {
    return Array.isArray(points) ? points.slice(0, FORECAST_MONTHS) : [];
  }

  // Выравнивает серию прогноза по общей оси labels; гасит разрыв, «прикрепляя»
  // первую точку прогноза к последнему фактическому значению (smooth transition).
  function alignForecast(points, field, labels, index, boundaryIndex, anchor) {
    const arr = new Array(labels.length).fill(null);
    let hasForecast = false;
    for (const p of points) {
      const idx = index.get(monthKey(p.year, p.month));
      if (idx !== undefined && idx > boundaryIndex) {
        arr[idx] = Number(p[field]) || 0;
        hasForecast = true;
      }
    }
    // Прикрепляем прогноз к последнему факту только если есть точки прогноза — иначе линия
    // из единственной точки на остановленном фоне рисует пустую легенду.
    if (hasForecast && anchor !== null && boundaryIndex >= 0) {
      arr[boundaryIndex] = anchor;
    }
    return arr;
  }

  function buildProductionOption(d) {
    const arpsSeries = forecastWindow(d.arpsWor.series);
    const mlSeries = forecastWindow(d.forecast);
    const actualKeys = d.actual.map((p) => monthKey(p.year, p.month));
    const axisSource = arpsSeries.length > 0 ? arpsSeries : mlSeries;
    const labels = actualKeys.concat(axisSource.map((p) => monthKey(p.year, p.month)));
    const index = new Map(labels.map((k, i) => [k, i]));
    const boundaryIndex = actualKeys.length - 1;
    const anchorOil = lastValue(d.actual, 'oil');
    const anchorWater = lastValue(d.actual, 'water');

    const factOil = labels.map((k, i) => (i <= boundaryIndex ? (Number(d.actual[i]?.oil) || 0) : null));
    const factWater = labels.map((k, i) => (i <= boundaryIndex ? (Number(d.actual[i]?.water) || 0) : null));
    const validationOil = alignForecast(d.validation, 'oil', labels, index, boundaryIndex, null);
    const arpsOil = alignForecast(arpsSeries, 'oilRate', labels, index, boundaryIndex, anchorOil);
    const arpsWater = alignForecast(arpsSeries, 'waterRate', labels, index, boundaryIndex, anchorWater);
    const mlOil = alignForecast(mlSeries, 'oil', labels, index, boundaryIndex, anchorOil);
    const mlWater = alignForecast(mlSeries, 'water', labels, index, boundaryIndex, anchorWater);
    const econLimit = labels.map((_, i) => (i >= boundaryIndex ? d.economicLimitRate : null));

    // Прогнозная обводнённость по месяцам (доли) — выводится в тултипе рядом с дебитом воды.
    const arpsWaterCut = new Map();
    for (const p of arpsSeries) {
      arpsWaterCut.set(monthKey(p.year, p.month), Number(p.waterCut));
    }
    const mlWaterCut = new Map();
    for (const p of mlSeries) {
      const oil = Number(p.oil) || 0;
      const water = Number(p.water) || 0;
      mlWaterCut.set(monthKey(p.year, p.month), oil + water > 0 ? water / (oil + water) : 0);
    }

    const series = [
      lineSeries('Нефть (факт)', factOil, PALETTE.oil, { area: true }),
      lineSeries('Вода (факт)', factWater, PALETTE.water)
    ];
    if (validationOil.some((v) => v !== null)) {
      series.push(lineSeries('Нефть (факт после отсечки)', validationOil, COLORS.valid, { dashed: true, opacity: 0.7 }));
    }
    if (arpsOil.some((v) => v !== null)) {
      series.push(lineSeries(OIL_ARPS, arpsOil, COLORS.arps));
    }
    if (arpsWater.some((v) => v !== null)) {
      series.push(lineSeries(WATER_ARPS, arpsWater, COLORS.waterArps, { dashed: true, opacity: 0.9 }));
    }
    if (mlOil.some((v) => v !== null)) {
      series.push(lineSeries(OIL_ML, mlOil, COLORS.ml, { dashed: true }));
    }
    if (mlWater.some((v) => v !== null)) {
      series.push(lineSeries(WATER_ML, mlWater, COLORS.waterMl, { dashed: true, opacity: 0.9 }));
    }
    series.push(lineSeries('Экономический предел', econLimit, COLORS.limit, { dashed: true }));

    // Выбранное ползунком окно аппроксимации Арпса — полупрозрачная область markArea
    // на линии факта, по которой подбираются q_i, D_i и b.
    const arpsRange = state.arpsRange;
    if (arpsRange && labels.length > 0 && series.length > 0) {
      const from = labels[Math.max(0, Math.min(labels.length - 1, arpsRange.start))];
      const to = labels[Math.max(0, Math.min(labels.length - 1, arpsRange.end))];
      series[0].markArea = {
        silent: true,
        itemStyle: { color: hexToRgba(COLORS.trend, 0.16) },
        label: {
          show: true,
          position: 'insideTop',
          color: PALETTE.muted,
          fontSize: 11,
          formatter: 'окно Арпса'
        },
        data: [[{ xAxis: from }, { xAxis: to }]]
      };
    }

    const option = lineChartOption(labels, series, { grid: CHART_GRID, yAxes: RATE_AXIS });
    option.tooltip.formatter = (items) => {
      if (!Array.isArray(items) || items.length === 0) {
        return '';
      }
      const key = items[0].axisValue;
      const rows = [`<strong>${key}</strong>`];
      for (const item of items) {
        const raw = item.value;
        if (raw === null || raw === undefined || raw === '-' || raw === '') {
          continue;
        }
        const value = Number(raw);
        if (!Number.isFinite(value)) {
          continue;
        }
        let row = `${item.marker}${item.seriesName}: ${fixed(value, 2)} м³/сут`;
        const waterCut = item.seriesName === WATER_ARPS ? arpsWaterCut.get(key)
          : item.seriesName === WATER_ML ? mlWaterCut.get(key) : undefined;
        if (waterCut !== undefined && Number.isFinite(waterCut)) {
          row += ` · обводнённость ${fixed(waterCut * 100, 1)} %`;
        }
        rows.push(row);
      }
      return rows.join('<br/>');
    };
    return option;
  }

  // Полулогарифмический график характеристики вытеснения: ВНФ от накопленной нефти (тыс. м³).
  // Показана вся история разработки — от нуля накопленной нефти до точки экономического предела,
  // поэтому видно, как обводнение месторождения/скважины росло с начала добычи. Участок тренда
  // выбирается ползунком: его точки подсвечиваются оранжевым, прямая ln(ВНФ) = A + B·Qн.нак
  // заякорена на фактический ВНФ отсечки и продлена до пересечения с пределом Wc = 98 %.
  function buildWorOption(d) {
    const wc = d.worChart || {};
    const points = state.samples.map((s) => [s.cumOil / 1000, s.wor]);

    const a = Number(wc.interceptA);
    const b = Number(wc.slopeB);
    const r2 = Number(wc.rSquared);
    const trendMonths = Number(wc.trendMonths) || 0;
    const waterCut = Number(wc.economicWaterCut) > 0 ? Number(wc.economicWaterCut) : 0.98;
    const worLimit = waterCut / (1 - waterCut);
    const econK = Number(wc.economicCumOil) / 1000;
    const lastK = points.length > 0 ? points[points.length - 1][0] : 0;
    const hasTrend = Number.isFinite(a) && Number.isFinite(b);

    // Границы выбранного участка — по индексам ползунка (точки отдаются вместе с месяцем).
    const range = state.worRange || { start: 0, end: Math.max(0, points.length - 1) };
    const trendFromK = points[range.start] ? points[range.start][0] : lastK;
    const trendToK = points[range.end] ? points[range.end][0] : lastK;
    const trendPoints = points.slice(range.start, range.end + 1);

    const sample = (fromK, toK, out) => {
      const steps = 60;
      for (let i = 0; i <= steps; i++) {
        const cumK = fromK + (toK - fromK) * (i / steps);
        const wor = Math.exp(a + b * (cumK * 1000));
        if (Number.isFinite(wor) && wor > 0) {
          out.push([cumK, wor]);
        }
      }
    };

    const trend = [];
    const extrap = [];
    if (hasTrend) {
      sample(trendFromK, trendToK, trend);
      // Экстраполяция до предела имеет смысл только при росте ВНФ (B > 0).
      if (b > 0 && Number.isFinite(econK) && econK > trendToK) {
        sample(trendToK, econK, extrap);
      }
    }

    const series = [];
    // Предел по обводнённости и точка пересечения с ним — на факте, чтобы подписи были
    // видны даже когда тренд не строится (B ≤ 0).
    const limitLines = [
      { yAxis: worLimit, label: { formatter: `Wc = ${fixed(waterCut * 100, 0)} %` } }
    ];
    if (Number.isFinite(econK) && econK > 0) {
      limitLines.push({ xAxis: econK, label: { formatter: `предел: ${fixed(econK, 0)} тыс. м³` } });
    }
    if (points.length > 0) {
      series.push({
        name: 'Факт (ВНФ)',
        type: 'scatter',
        data: points,
        symbolSize: 5,
        itemStyle: { color: PALETTE.water, opacity: 0.6 },
        markLine: {
          silent: true,
          symbol: 'none',
          lineStyle: { color: COLORS.limit, type: 'dotted', width: 1 },
          label: { color: PALETTE.muted },
          data: limitLines
        }
      });
    }
    // Точки, попавшие в выбранное ползунком окно, — ярко-оранжевые поверх фактических.
    if (trendPoints.length > 0) {
      series.push({
        name: 'Точки выбранного участка',
        type: 'scatter',
        data: trendPoints,
        symbolSize: 9,
        z: 5,
        itemStyle: { color: COLORS.trendPoints, borderColor: PALETTE.panel, borderWidth: 1 }
      });
    }
    if (trend.length > 0) {
      const r2Label = Number.isFinite(r2) ? ` (R² = ${r2.toFixed(3)}, ${trendMonths} мес.)` : '';
      series.push({
        name: `Тренд ln(ВНФ) = A + B·Qн.нак${r2Label}`,
        type: 'line',
        data: trend,
        showSymbol: false,
        lineStyle: { color: COLORS.trend, width: 2 },
        itemStyle: { color: COLORS.trend }
      });
    }
    if (extrap.length > 0) {
      series.push({
        name: 'Экстраполяция до предела',
        type: 'line',
        data: extrap,
        showSymbol: false,
        lineStyle: { color: COLORS.limit, width: 2, type: 'dashed' },
        itemStyle: { color: COLORS.limit }
      });
    }

    // Ось X — вся история разработки от 0 до точки экономического предела: обрезка до окна
    // тренда скрывала кривую обводнения с начала добычи.
    const hasPoints = points.length > 0;
    const xMax = hasPoints
      ? (Number.isFinite(econK) && econK > lastK ? econK * 1.02 : lastK * 1.05)
      : undefined;

    // Адаптивная логарифмическая ось Y: от минимального положительного факта ВНФ (не ниже 0.01)
    // до 100. Без этого прямая тренда на узком диапазоне выглядела плоской горизонталью.
    let minWor = Infinity;
    let maxWor = 0;
    for (const p of points) {
      if (p[1] > 0) {
        minWor = Math.min(minWor, p[1]);
        maxWor = Math.max(maxWor, p[1]);
      }
    }
    const yMin = Number.isFinite(minWor) ? Math.min(1, Math.max(0.01, minWor * 0.5)) : 0.01;
    const yMax = Math.max(100, maxWor * 1.1);

    return {
      backgroundColor: 'transparent',
      animationDuration: 400,
      textStyle: { fontFamily: CHART_FONT, color: PALETTE.text },
      grid: { left: 64, right: 24, top: 42, bottom: 54 },
      tooltip: {
        trigger: 'item',
        backgroundColor: PALETTE.panel,
        borderColor: PALETTE.border,
        textStyle: { color: PALETTE.text, fontSize: 12 },
        formatter: (p) => {
          const x = p.value[0];
          const y = p.value[1];
          return `${p.seriesName}<br/>Qн.нак: ${fixed(x, 2)} тыс. м³<br/>ВНФ: ${fixed(y, 2)}`;
        }
      },
      legend: {
        bottom: 0,
        textStyle: { color: PALETTE.muted },
        icon: 'roundRect',
        itemWidth: 14,
        itemHeight: 10
      },
      xAxis: {
        type: 'value',
        name: 'Qн.нак, тыс. м³',
        min: 0,
        max: xMax,
        nameTextStyle: { color: PALETTE.muted },
        axisLabel: { color: PALETTE.muted },
        axisLine: { lineStyle: { color: PALETTE.border } },
        splitLine: { lineStyle: { color: PALETTE.border } }
      },
      yAxis: {
        type: 'log',
        logBase: 10,
        name: 'ВНФ, м³/м³',
        min: yMin,
        max: yMax,
        nameTextStyle: { color: PALETTE.muted },
        axisLabel: { color: PALETTE.muted },
        splitLine: { lineStyle: { color: PALETTE.border } }
      },
      series
    };
  }

  function destroyChart(chart) {
    if (chart) {
      chart.dispose();
    }
  }

  // Полная перерисовка обоих графиков: notMerge = true заменяет опцию целиком, поэтому
  // пересчёт по ползункам обновляет серии и подсветку без пересоздания инстансов ECharts.
  function renderCharts(d) {
    return whenFontsReady().then(() => {
      if (!chartProd) {
        chartProd = echarts.init(document.getElementById('forecastChart'));
      }
      chartProd.setOption(buildProductionOption(d), true);
      if (!chartWor) {
        chartWor = echarts.init(document.getElementById('worChart'));
      }
      chartWor.setOption(buildWorOption(d), true);
      showSkeleton('forecastChart-skeleton', false);
      showSkeleton('worChart-skeleton', false);
    });
  }

  function metricTile(label, value, hint) {
    const h = hint ? `<span class="metric-hint">${hint}</span>` : '';
    return `<div class="metric"><span class="metric-label">${label}</span>` +
      `<span class="metric-value">${value}</span>${h}</div>`;
  }

  function num(value, digits) {
    const n = Number(value);
    if (!Number.isFinite(n)) {
      return '—';
    }
    return digits === undefined
      ? formatNumber(n)
      : n.toLocaleString('ru-RU', { minimumFractionDigits: digits, maximumFractionDigits: digits });
  }

  function pct(value) {
    return Number.isFinite(Number(value)) ? `${formatNumber(Number(value))} %` : '—';
  }

  function renderMetrics(d) {
    const el = document.getElementById('forecast-metrics');
    const empty = document.getElementById('metrics-empty');
    const arps = d.arpsWor && d.arpsWor.arps ? d.arpsWor.arps : null;
    const aAcc = d.arpsAccuracy || (d.arpsWor && d.arpsWor.accuracy) || null;
    const mlAcc = d.mlAccuracy || null;
    const series = d.arpsWor && Array.isArray(d.arpsWor.series) ? d.arpsWor.series : [];
    const lastWc = series.length ? series[series.length - 1].waterCut : null;
    const oiz = d.arpsWor ? Number(d.arpsWor.remainingReserves) : NaN;
    const cumOil = d.arpsWor ? Number(d.arpsWor.cumOilAtCutoff) : NaN;
    const econCumOil = d.arpsWor ? Number(d.arpsWor.economicCumOil) : NaN;
    const wor = d.arpsWor && d.arpsWor.wor ? d.arpsWor.wor : null;
    const limit = d.arpsWor && d.arpsWor.economicLimit
      ? monthKey(d.arpsWor.economicLimit.year, d.arpsWor.economicLimit.month)
      : null;

    if (!arps && !aAcc && !mlAcc) {
      el.hidden = true;
      empty.hidden = false;
      return;
    }
    el.hidden = false;
    empty.hidden = true;

    const tiles = [];
    // ОИЗ и точка предела на графике ВНФ считаются от одной величины:
    // накопленная нефть на отсечке + ОИЗ = Qн.нак в точке экономического предела.
    const limitHint = limit
      ? `предел: ${limit} · Qн.нак ${num(econCumOil / 1000)} тыс. м³ · `
        + (d.arpsWor.economicLimitByWaterCut ? 'по обводнённости 98 %' : `по дебиту ${fixed(d.economicLimitRate, 1)} м³/сут`)
      : '';
    tiles.push(metricTile('Накопленная нефть (отсечка)', `${num(cumOil / 1000)} тыс. м³`));
    tiles.push(metricTile('ОИЗ до предела',
      d.isStopped ? '0' : `${num(oiz / 1000)} тыс. м³`,
      limitHint));
    if (arps) {
      tiles.push(metricTile('D<sub>i</sub> (мес⁻¹)', num(arps.diMonthly, 4)));
      tiles.push(metricTile('D<sub>i</sub> (год⁻¹)', num(arps.diAnnual, 3)));
      tiles.push(metricTile('Эфф. падение за год', pct(arps.diAnnualPct)));
      tiles.push(metricTile('Показатель b', num(arps.b, 2)));
    }
    const arpsStart = d.arpsWor ? d.arpsWor.arpsWindowStart : null;
    const arpsEnd = d.arpsWor ? d.arpsWor.arpsWindowEnd : null;
    if (arpsStart && arpsEnd) {
      tiles.push(metricTile('Окно аппроксимации Арпса',
        `${num(d.arpsWor.arpsWindowMonths, 0)} мес.`,
        `${arpsStart} — ${arpsEnd}${state.arpsManual ? ' · ползунок' : ' · авто'}`));
    }
    if (wor) {
      const startK = Number(wor.trendStartCumOil) / 1000;
      const endK = Number(wor.trendEndCumOil) / 1000;
      const hint = Number.isFinite(startK) && Number.isFinite(endK) && endK > 0
        ? `Qн.нак ${num(startK)} — ${num(endK)} тыс. м³ · ${wor.trendMonths} мес.`
        : '';
      tiles.push(metricTile('R² тренда ВНФ', num(wor.rSquared, 3), hint));
    }
    if (lastWc !== null && lastWc !== undefined) {
      tiles.push(metricTile('Прогнозная обводнённость', pct(lastWc * 100)));
    }
    tiles.push(metricTile('Арпс+ВНФ — MAPE',
      aAcc && aAcc.mape != null ? pct(aAcc.mape) : '—',
      aAcc && aAcc.mae != null ? `MAE ${num(aAcc.mae, 1)} м³/сут` : ''));
    tiles.push(metricTile('CatBoost+ONNX — MAPE',
      mlAcc && mlAcc.mape != null ? pct(mlAcc.mape) : '—',
      mlAcc && mlAcc.mae != null ? `MAE ${num(mlAcc.mae, 1)} м³/сут` : ''));
    tiles.push(metricTile('Отсечка истории', d.cutoffDate || '—', d.isStopped ? 'фонд остановлен' : ''));
    el.innerHTML = tiles.join('');
  }

  // Подпись окна аппроксимации Арпса: границы, длина и способ выбора (авто или ползунок).
  function arpsWindowText(d) {
    const start = d.arpsWor ? d.arpsWor.arpsWindowStart : null;
    const end = d.arpsWor ? d.arpsWor.arpsWindowEnd : null;
    if (!start || !end) {
      return '';
    }
    const months = Number(d.arpsWor.arpsWindowMonths) || 0;
    return ` Окно аппроксимации Арпса: ${start} — ${end} (${months} мес., `
      + `${state.arpsManual ? 'ползунок' : 'авто'}).`;
  }

  function renderNote(d) {
    const el = document.getElementById('forecast-note');
    const boundary = d.boundary ? monthKey(d.boundary.year, d.boundary.month) : '—';
    const series = d.arpsWor && Array.isArray(d.arpsWor.series) ? d.arpsWor.series : [];
    const first = series[0] || (d.forecast && d.forecast[0]) || null;
    const last = series.length ? series[series.length - 1] : first;
    const windowText = arpsWindowText(d);
    let text;
    if (d.isStopped) {
      text = `Фонд остановлен к ${boundary}: базовый прогноз без ГТМ — 0 (без «воскрешения»). `
        + `Кривые падения и ВНФ ниже — ретроспективная характеристика выработки.${windowText}`;
    } else if (first && last) {
      text = `Факт до ${boundary}; прогноз ${monthKey(first.year, first.month)} — ${monthKey(last.year, last.month)} `
        + `(ровно ${FORECAST_MONTHS} мес.). Дебиты в м³/сут.${windowText}`;
    } else {
      text = `Факт до ${boundary}.${windowText}`;
    }
    el.textContent = text;
  }

  // Подпись к графику ВНФ: какой участок тренда выбран (авто или ползунок), R² и точка предела.
  function renderWorNote(d) {
    const el = document.getElementById('wor-note');
    if (el === null) {
      return;
    }
    const wc = d.worChart || {};
    const range = state.worRange;
    const r2 = Number(wc.rSquared);
    const econK = Number(wc.economicCumOil) / 1000;
    const r2Text = Number.isFinite(r2) ? `R² = ${r2.toFixed(3)}` : 'R² —';
    const parts = [];
    if (range && state.samples[range.start] && state.samples[range.end]) {
      const startK = state.samples[range.start].cumOil / 1000;
      const endK = state.samples[range.end].cumOil / 1000;
      parts.push(`Участок тренда (${state.worManual ? 'ползунок' : 'авто'}, ${wc.trendMonths || 0} мес., ${r2Text}): `
        + `Qн.нак ${num(startK)} — ${num(endK)} тыс. м³.`);
    } else {
      parts.push('Полулогарифмический график: ВНФ от накопленной нефти, тренд и экстраполяция до предела.');
    }
    if (Number.isFinite(econK) && econK > 0) {
      parts.push(`Экономический предел — Qн.нак ${num(econK)} тыс. м³ (ВНФ 49 при обводнённости 98 %).`);
    }
    if (d.isStopped) {
      parts.push('Фонд остановлен на отсечке — тренд и экстраполяция ретроспективные, ОИЗ = 0.');
    }
    el.textContent = parts.join(' ');
  }

  function showSkeleton(id, visible) {
    const el = document.getElementById(id);
    if (el !== null) {
      el.hidden = !visible;
    }
  }

  function setPlaceholder(visible) {
    document.getElementById('forecast-placeholder').hidden = !visible;
  }

  function showError(error) {
    showSkeleton('forecastChart-skeleton', false);
    showSkeleton('worChart-skeleton', false);
    document.getElementById('error-text').textContent =
      'Не удалось загрузить прогноз: ' + (error && error.message ? error.message : error);
    const el = document.getElementById('forecast-error');
    if (el !== null) {
      el.hidden = false;
    }
  }

  function hideError() {
    const el = document.getElementById('forecast-error');
    if (el !== null) {
      el.hidden = true;
    }
  }

  // --- Ползунки базовых участков тренда -----------------------------------------

  // Соответствие «месяц → индекс»: авто-границы окон приходят с сервера месяцами "yyyy-MM".
  function windowFromMonths(keys, startMonth, endMonth) {
    if (!Array.isArray(keys) || keys.length === 0 || !startMonth || !endMonth) {
      return null;
    }
    const start = keys.indexOf(String(startMonth));
    const end = keys.indexOf(String(endMonth));
    if (start < 0 || end < 0) {
      return null;
    }
    return { start: Math.min(start, end), end: Math.max(start, end) };
  }

  function fullRange(length) {
    return length > 0 ? { start: 0, end: length - 1 } : null;
  }

  // Приводит окно к диапазону массива и к порядку start ≤ end.
  function clampRange(range, length) {
    if (!range || length <= 0) {
      return null;
    }
    const max = length - 1;
    const toIndex = (value) => Math.min(max, Math.max(0, Math.round(Number(value) || 0)));
    let start = toIndex(range.start);
    let end = toIndex(range.end);
    if (start > end) {
      const swap = start;
      start = end;
      end = swap;
    }
    return { start, end };
  }

  // Один трек и два нативных ползунка: позиции «бегунков», заливка выбранного окна и подписи.
  function setRangeControl(prefix, range, maxIndex, summary, label) {
    const start = document.getElementById(`${prefix}-start`);
    const end = document.getElementById(`${prefix}-end`);
    const fill = document.getElementById(`${prefix}-fill`);
    const summaryEl = document.getElementById(`${prefix}-range-label`);
    const startLabel = document.getElementById(`${prefix}-start-label`);
    const endLabel = document.getElementById(`${prefix}-end-label`);
    if (!start || !end || !fill || !summaryEl || !startLabel || !endLabel) {
      return;
    }

    start.min = '0';
    start.max = String(maxIndex);
    end.min = '0';
    end.max = String(maxIndex);
    start.value = String(range.start);
    end.value = String(range.end);

    const percent = (value) => (maxIndex > 0 ? (value / maxIndex) * 100 : 0);
    fill.style.left = `${percent(range.start)}%`;
    fill.style.width = `${Math.max(0, percent(range.end) - percent(range.start))}%`;
    summaryEl.textContent = summary;
    startLabel.textContent = label(range.start);
    endLabel.textContent = label(range.end);
  }

  // Синхронизирует оба ползунка с state: границы, заливку, подписи и кнопку «Сбросить».
  function syncRangeControls() {
    const arpsWrap = document.getElementById('arps-range');
    const worWrap = document.getElementById('wor-range');
    if (!arpsWrap || !worWrap) {
      return;
    }

    const arpsLength = state.labels.length;
    if (state.arpsRange && arpsLength > 1) {
      const range = state.arpsRange;
      const monthOf = (index) => state.labels[index] || '—';
      arpsWrap.hidden = false;
      setRangeControl(
        'arps',
        range,
        arpsLength - 1,
        `${monthOf(range.start)} — ${monthOf(range.end)} · ${range.end - range.start + 1} мес.`
          + (state.arpsManual ? ' · вручную' : ' · авто'),
        monthOf);
      document.getElementById('arps-reset').disabled = !state.arpsManual;
    } else {
      arpsWrap.hidden = true;
    }

    const worLength = state.samples.length;
    if (state.worRange && worLength > 1) {
      const range = state.worRange;
      const cumOf = (index) => `${num(state.samples[index].cumOil / 1000)} тыс. м³`;
      worWrap.hidden = false;
      setRangeControl(
        'wor',
        range,
        worLength - 1,
        `${cumOf(range.start)} — ${cumOf(range.end)} · ${range.end - range.start + 1} точ.`
          + (state.worManual ? ' · вручную' : ' · авто'),
        cumOf);
      document.getElementById('wor-reset').disabled = !state.worManual;
    } else {
      worWrap.hidden = true;
    }
  }

  // Перетаскивание «бегунков»: границы не пересекаются и не сжимаются меньше трёх точек,
  // затем с задержкой 250 мс уходит запрос пересчёта.
  function wireRange(prefix, lengthOf, onChange) {
    const start = document.getElementById(`${prefix}-start`);
    const end = document.getElementById(`${prefix}-end`);
    if (!start || !end) {
      return;
    }

    const minSpan = MIN_WINDOW_POINTS - 1;
    const handle = (which) => () => {
      const length = lengthOf();
      if (length < MIN_WINDOW_POINTS) {
        return;
      }
      const maxIndex = length - 1;
      let nextStart = Math.min(maxIndex, Math.max(0, Number(start.value) || 0));
      let nextEnd = Math.min(maxIndex, Math.max(0, Number(end.value) || 0));
      if (nextStart > nextEnd) {
        if (which === 'start') {
          nextStart = nextEnd;
        } else {
          nextEnd = nextStart;
        }
      }
      if (nextEnd - nextStart < minSpan) {
        if (which === 'start') {
          nextStart = Math.max(0, nextEnd - minSpan);
        } else {
          nextEnd = Math.min(maxIndex, nextStart + minSpan);
        }
      }
      onChange({ start: nextStart, end: nextEnd });
      syncRangeControls();
      scheduleWindowReload();
    };

    start.addEventListener('input', handle('start'));
    end.addEventListener('input', handle('end'));
  }

  // «Сбросить на авто-выбор»: окно возвращается к результату серверного автоподбора.
  function resetArpsWindow() {
    state.arpsManual = false;
    state.arpsRange = state.autoArps || fullRange(state.labels.length);
    syncRangeControls();
    scheduleWindowReload();
  }

  function resetWorWindow() {
    state.worManual = false;
    state.worRange = state.autoWor || fullRange(state.samples.length);
    syncRangeControls();
    scheduleWindowReload();
  }

  // Пара месяцев "yyyy-MM" для запроса пересчёта; null — ползунок не трогали (авто-выбор сервера).
  function windowParams(manual, keys, range) {
    if (!manual || !range || keys.length === 0) {
      return null;
    }
    const start = keys[range.start];
    const end = keys[range.end];
    return start && end ? { start, end } : null;
  }

  function scheduleWindowReload() {
    if (windowTimer !== null) {
      clearTimeout(windowTimer);
    }
    windowTimer = setTimeout(() => {
      windowTimer = null;
      reloadWindows();
    }, WINDOW_DEBOUNCE_MS);
  }

  function setScope(scope) {
    currentScope = scope;
    document.getElementById('scope-field').classList.toggle('active', scope === 'field');
    document.getElementById('scope-well').classList.toggle('active', scope === 'well');
    document.getElementById('well-select').hidden = scope !== 'well';
    load();
  }

  function setMode(mode) {
    currentMode = mode;
    document.getElementById('mode-retro').classList.toggle('active', mode === 'retro');
    document.getElementById('mode-current').classList.toggle('active', mode === 'current');
    load();
  }

  // Пересчёт по ползункам: тот же /api/forecast с выбранными окнами (debounce 250 мс).
  async function reloadWindows() {
    if (!state.data) {
      return;
    }
    const seq = ++windowSeq;
    const arpsWindow = windowParams(state.arpsManual, state.labels, state.arpsRange);
    const worWindow = windowParams(state.worManual, state.samples.map((s) => s.key), state.worRange);
    try {
      const data = await fetchJson(FORECAST_ENDPOINT(currentWellId(), currentMode, arpsWindow, worWindow));
      if (seq !== windowSeq) {
        return;
      }
      const d = parseForecast(data);
      if (!d) {
        return;
      }
      await applyData(d, { arpsRequested: Boolean(arpsWindow), worRequested: Boolean(worWindow) });
    } catch (error) {
      if (seq !== windowSeq) {
        return;
      }
      showError(error);
    }
  }

  // Раскладывает ответ API по состоянию: месяцы факта, точки ВНФ, авто-окна и сами графики.
  function applyData(d, opts) {
    const options = opts || {};
    state.data = d;
    state.labels = d.actual.map((p) => monthKey(p.year, p.month));
    state.samples = (Array.isArray(d.worChart.actual) ? d.worChart.actual : [])
      .map((p) => ({
        key: monthKey(p.year, p.month),
        cumOil: Number(p.cumOil) || 0,
        wor: Number(p.wor) || 0
      }))
      .filter((p) => p.cumOil > 0 && p.wor > 0);

    const arpsAuto = windowFromMonths(
      state.labels,
      d.arpsWor ? d.arpsWor.arpsWindowStart : null,
      d.arpsWor ? d.arpsWor.arpsWindowEnd : null);
    const worAuto = windowFromMonths(
      state.samples.map((s) => s.key),
      d.worChart ? d.worChart.trendStartMonth : null,
      d.worChart ? d.worChart.trendEndMonth : null);

    // Авто-окно обновляется только когда соответствующий ползунок не участвовал в запросе.
    if (!options.arpsRequested) {
      state.autoArps = arpsAuto;
      if (!state.arpsManual) {
        state.arpsRange = arpsAuto;
      }
    }
    if (!options.worRequested) {
      state.autoWor = worAuto;
      if (!state.worManual) {
        state.worRange = worAuto;
      }
    }

    state.arpsRange = clampRange(state.arpsRange || fullRange(state.labels.length), state.labels.length);
    state.worRange = clampRange(state.worRange || fullRange(state.samples.length), state.samples.length);

    syncRangeControls();
    renderNote(d);
    renderWorNote(d);
    renderMetrics(d);
    return renderCharts(d);
  }

  // Текущая скважина: null — прогноз по месторождению.
  function currentWellId() {
    if (currentScope !== 'well') {
      return null;
    }
    const value = Number(document.getElementById('well-select').value);
    return Number.isFinite(value) ? value : null;
  }

  async function load() {
    const seq = ++loadSeq;
    // Ответы пересчёта по прежним данным больше не нужны: ползунки сейчас сбросятся.
    windowSeq++;
    if (windowTimer !== null) {
      clearTimeout(windowTimer);
      windowTimer = null;
    }
    hideError();
    setPlaceholder(false);
    showSkeleton('forecastChart-skeleton', true);
    showSkeleton('worChart-skeleton', true);
    destroyChart(chartProd);
    chartProd = null;
    destroyChart(chartWor);
    chartWor = null;

    // Смена области/режима — новые данные, окна участков снова выбираются автоматически.
    state.arpsManual = false;
    state.worManual = false;
    state.arpsRange = null;
    state.worRange = null;

    try {
      const data = await fetchJson(FORECAST_ENDPOINT(currentWellId(), currentMode));
      if (seq !== loadSeq) {
        return;
      }
      const d = parseForecast(data);
      if (!d) {
        showSkeleton('forecastChart-skeleton', false);
        showSkeleton('worChart-skeleton', false);
        setPlaceholder(true);
        return;
      }
      await applyData(d, { arpsRequested: false, worRequested: false });
    } catch (error) {
      if (seq !== loadSeq) {
        return;
      }
      showError(error);
    }
  }

  function populateWells() {
    const select = document.getElementById('well-select');
    select.innerHTML = wells
      .map((well) => `<option value="${well.wellId}">${well.name} (${well.field})</option>`)
      .join('');
  }

  function wireControls() {
    if (controlsWired) {
      return;
    }
    controlsWired = true;
    document.getElementById('scope-field').addEventListener('click', () => setScope('field'));
    document.getElementById('scope-well').addEventListener('click', () => setScope('well'));
    document.getElementById('mode-retro').addEventListener('click', () => setMode('retro'));
    document.getElementById('mode-current').addEventListener('click', () => setMode('current'));
    document.getElementById('well-select').addEventListener('change', load);
    document.getElementById('retry').addEventListener('click', load);
    document.getElementById('error-retry').addEventListener('click', retry);
    wireRange('arps', () => state.labels.length, (range) => {
      state.arpsRange = range;
      state.arpsManual = true;
    });
    wireRange('wor', () => state.samples.length, (range) => {
      state.worRange = range;
      state.worManual = true;
    });
    document.getElementById('arps-reset').addEventListener('click', resetArpsWindow);
    document.getElementById('wor-reset').addEventListener('click', resetWorWindow);
  }

  async function retry() {
    hideError();
    if (wells.length === 0) {
      await init();
      return;
    }
    await load();
  }

  // Поддержка перехода с кнопки «Открыть прогноз» из AI-чата: /forecast.html?wellId=3.
  // Без параметра остаётся прогноз по месторождению (поведение по умолчанию).
  function applyQueryParams() {
    let wellId = null;
    try {
      const params = new URLSearchParams(window.location.search);
      const raw = params.get('wellId');
      if (raw !== null && /^\d+$/.test(raw)) {
        wellId = Number(raw);
      }
    } catch (error) {
      wellId = null;
    }
    if (wellId === null || !wells.some((well) => Number(well.wellId) === wellId)) {
      return;
    }
    const select = document.getElementById('well-select');
    if (select === null) {
      return;
    }
    select.value = String(wellId);
    currentScope = 'well';
    document.getElementById('scope-field').classList.toggle('active', false);
    document.getElementById('scope-well').classList.toggle('active', true);
    select.hidden = false;
  }

  async function init() {
    hideError();
    try {
      const data = await fetchJson('/api/wells');
      wells = Array.isArray(data) ? data : [];
    } catch (error) {
      wells = [];
      console.error('Список скважин не загружен', error);
    }

    if (wells.length === 0) {
      showError(new Error('Список скважин пуст'));
      return;
    }

    populateWells();
    wireControls();
    applyQueryParams();
    await load();
  }

  window.addEventListener('resize', () => {
    if (chartProd) {
      chartProd.resize();
    }
    if (chartWor) {
      chartWor.resize();
    }
  });

  init();
})();
