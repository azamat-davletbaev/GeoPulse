'use strict';

// Карта скважин Volve. Всё состояние модуля живёт в локальной области видимости
// (IIFE): глобальных map/chart больше нет. Данные приходят только из API.
(function () {
  const {
    fetchJson,
    postJson,
    mapLimit,
    formatNumber,
    escapeHtml,
    monthKey,
    PALETTE,
    lineSeries,
    lineChartOption,
    whenFontsReady
  } = window.GeoPulse;

  // ---------- Именованные константы (магические числа вынесены сюда) ----------

  // Вводная анимация: старт с вида Северной Европы, затем плавный перелёт к кусту скважин.
  // Финальный зум 14: на 13 устья сливаются в одно пятно.
  const INTRO_CENTER = [60.9, 8.6];
  const INTRO_ZOOM = 4;
  const INTRO_TARGET_ZOOM = 14;
  const INTRO_DURATION_MS = 2600;
  const INTRO_SAFETY_MS = 700;
  // Полёт стартует после первого load тайлов; дольше этого таймаута не ждём.
  const INTRO_TILE_WAIT_MS = 1500;
  const TRAJECTORY_CASCADE_DELAY_MS = 150;
  const INTRO_SESSION_KEY = 'geopulse.introSeen';

  // Помесячные данные грузим по две скважины за раз: серверный лимит ClickHouse —
  // 1 ГиБ, параллельный шторм запросов давал MEMORY_LIMIT_EXCEEDED.
  const MONTHLY_REQUEST_LIMIT = 2;

  // Мобильная панель скважины — нижний лист высотой 76dvh (style.css,
  // @media (max-width: 768px)). На телефоне куст центрируется не в центре карты,
  // а в её видимой верхней части — иначе скважины уезжают под панель.
  const MOBILE_LAYOUT_QUERY = '(max-width: 768px)';
  // Свёрнутый нижний лист оставляет у нижнего края полоску 56px с рукояткой и
  // вкладками (transform в style.css) — высота, на которую карта перекрыта.
  const SHEET_COLLAPSED_PEEK_PX = 56;
  // Смещение пальца для сворачивания/разворачивания листа, px.
  const SHEET_SWIPE_THRESHOLD_PX = 40;
  // Сдвиг, после которого касание считается жестом, а не тапом по вкладке.
  const SHEET_DRAG_START_PX = 6;
  // После свайпа браузер может прислать click по рукоятке — гасим его, мс.
  const SHEET_CLICK_SUPPRESS_MS = 400;
  // Запас по краям видимой области при подгонке куста над панелью, px.
  const PANEL_FIT_PADDING_PX = 20;
  // Панель показывается сменой display (без CSS-перехода), но размер контейнера
  // Leaflet читает уже после раскладки — подгонка выполняется следующим тиком.
  const PANEL_FIT_DELAY_MS = 60;
  // Задержка проверки подгона: анимация зума Leaflet заканчивается через 250 мс
  // своим _onZoomTransitionEnd, который может вернуть прежний вид карты.
  const PANEL_FIT_RETRY_MS = 400;

  // Данные на карте скрыты до конца вводного полёта: с высоты космоса семь устьев
  // сливаются в оранжевое пятно. Класс на контейнере карты гасит панели слоёв
  // (opacity 0), а его снятие даёт плавный fade-in ~400 мс — переход в style.css.
  const MAP_DATA_PENDING_CLASS = 'data-pending';

  // Тайлы Esri World Light Gray Base (Canvas-сервис ArcGIS, без API-ключа):
  // светлая подложка внутри тёмного UI — на ней янтарные траектории читаются лучше,
  // чем на прежней тёмной карте. Порядок уровней — {z}/{y}/{x}, как у сервиса.
  const TILE_URL = 'https://services.arcgisonline.com/ArcGIS/rest/services/Canvas/World_Light_Gray_Base/MapServer/tile/{z}/{y}/{x}';
  const TILE_MAX_ZOOM = 16;
  const TILE_ATTRIBUTION =
    'Tiles &copy; <a href="https://www.esri.com/">Esri</a> — Source: Esri, HERE, Garmin, ' +
    '&copy; <a href="https://www.openstreetmap.org/copyright">OpenStreetMap</a> contributors';

  // Второй слой — подписи мест (Reference). Показывается только на зуме ≥ 11,
  // чтобы старт полёта над океаном был чистым (подписи малы и всё равно нечитаемы).
  const LABEL_TILE_URL = 'https://services.arcgisonline.com/ArcGIS/rest/services/Canvas/World_Light_Gray_Reference/MapServer/tile/{z}/{y}/{x}';
  const LABEL_TILE_OPACITY = 0.9;
  const LABEL_MIN_ZOOM = 11;
  const LABEL_PANE = 'labels';
  // Выше тайлов (200) и ниже траекторий (390): подписи мест не перекрывают скважины.
  const LABEL_PANE_Z_INDEX = 250;

  // Постоянные подписи скважин у устьев.
  const WELL_LABEL_MIN_ZOOM = 13;
  const WELL_LABEL_OFFSET_X = 8;
  // Устья Volve лежат в пятне ~10 м: на рабочих зумах это 2–4 px, поэтому подписи
  // идут колонкой с шагом 24 px — плашка подписи ~19 px, запас покрывает разброс точек.
  const WELL_LABEL_STEP_Y = 24;

  // Подписи забоев: конечная точка траектории, значение MD берётся из данных замера.
  const BOTTOMHOLE_LABEL_MIN_ZOOM = 13;
  const BOTTOMHOLE_LABEL_OFFSET_X = 7;

  // Стиль траекторий: тонкая обводка вместо прежнего свечения — glow на светлой карте
  // выглядит грязью. Сама линия остаётся янтарной.
  const TRAJECTORY_COLOR = PALETTE.oil;
  const TRAJECTORY_CORE_WEIGHT = 2;
  const TRAJECTORY_CORE_OPACITY = 0.95;
  const TRAJECTORY_EDGE_COLOR = 'rgba(120, 73, 12, 0.35)';
  const TRAJECTORY_EDGE_WEIGHT = 3.5;

  // Подсветка выбранной скважины: бирюза читается и на янтарной линии, и на светлых
  // тайлах. Толщина линии +1 px, у устья — бирюзовая заливка в белой обводке.
  // Это цвет выбора, а не палитра графиков: «Нефть» везде остаётся янтарной.
  const SELECTION_COLOR = '#2dd4bf';
  const SELECTION_EDGE_COLOR = 'rgba(45, 212, 191, 0.30)';
  const SELECTION_LINE_WEIGHT_BONUS = 1;
  const SELECTION_FILL_OPACITY = 1;

  // Маркеры устья и забоя. С зума WELLHEAD_COMPACT_MIN_ZOOM устья уменьшаются:
  // в плотном кусте крупные кружки сливаются в одно пятно.
  const WELLHEAD_RADIUS = 5;
  const WELLHEAD_RADIUS_COMPACT = 3.5;
  const WELLHEAD_COMPACT_MIN_ZOOM = 14;
  const WELLHEAD_FILL_COLOR = PALETTE.oil;
  const WELLHEAD_FILL_OPACITY = 0.85;
  const WELLHEAD_STROKE_COLOR = '#ffffff';
  const WELLHEAD_IDLE_WEIGHT = 1.6;
  const WELLHEAD_IDLE_WEIGHT_COMPACT = 1.2;
  const WELLHEAD_ACTIVE_WEIGHT = 2.4;
  const BOTTOMHOLE_RADIUS = 4;
  const BOTTOMHOLE_COLOR = PALETTE.oil;
  const BOTTOMHOLE_WEIGHT = 1.5;
  const BOTTOMHOLE_OPACITY = 0.7;

  // Панели слоёв задают и порядок отрисовки, и приоритет клика при пересечении
  // объектов: устье (overlay-панель Leaflet, 400) > линия (390) > забой (380).
  const TRAJECTORY_PANE = 'trajectories';
  const TRAJECTORY_PANE_Z_INDEX = 390;
  const BOTTOMHOLE_PANE = 'bottomholes';
  const BOTTOMHOLE_PANE_Z_INDEX = 380;

  // Слои SODIR (лицензии и контуры месторождений). Пейны ниже подписей (250) и
  // траекторий (390), чтобы скважины Volve оставались поверх; по умолчанию выключены.
  const LICENCE_PANE = 'licences';
  const LICENCE_PANE_Z_INDEX = 210;
  const FIELD_PANE = 'fields';
  const FIELD_PANE_Z_INDEX = 220;
  const SODIR_LICENCE_STYLE = {
    color: '#3b82f6',
    weight: 1.25,
    opacity: 0.9,
    fillColor: '#3b82f6',
    fillOpacity: 0.06
  };
  const SODIR_FIELD_STYLE = {
    color: '#16a34a',
    weight: 1.5,
    opacity: 0.9,
    fillColor: '#16a34a',
    fillOpacity: 0.08
  };
  // Подсветка выбранного полигона SODIR (лицензия/месторождение): бирюзовая
  // обводка толще базовой и заметная заливка — тот же цвет выбора, что у
  // скважины Volve (SELECTION_COLOR).
  const SODIR_SELECTED_WEIGHT_BONUS = 1.5;
  const SODIR_SELECTED_FILL_OPACITY = 0.22;

  // Слой устьев стволов SODIR: ~8 500 точек рисуются через Canvas-рендерер Leaflet
  // в отдельном пейне (выше полигонов, ниже подписей и траекторий Volve). Цвет
  // точки выводится из существующего свойства purpose (бэкенд отдаёт wlbPurpose).
  const SODIR_WELLBORE_PANE = 'wellbores';
  const SODIR_WELLBORE_PANE_Z_INDEX = 230;
  const SODIR_WELLBORE_RADIUS = 4;
  // Допуск клика по кружку ствола, px: радиус точки плюс запас на промах мышью.
  // Canvas закрыт для DOM-событий (style.css), попадание считает findWellboreAt.
  const SODIR_WELLBORE_CLICK_TOLERANCE = 2;
  const SODIR_WELLBORE_COLOR_DEVELOPMENT = '#3b82f6';
  const SODIR_WELLBORE_COLOR_EXPLORATION = '#f97316';
  const SODIR_WELLBORE_COLOR_OTHER = '#9ca3af';
  const SODIR_WELLBORE_DEVELOPMENT_PURPOSES = new Set(['PRODUCTION', 'INJECTION']);
  const SODIR_WELLBORE_EXPLORATION_PURPOSES = new Set(['WILDCAT', 'APPRAISAL', 'OBSERVATION']);

  // Левый сайдбар месторождений: перелёт к контуру поля / кусту Volve.
  const FIELD_FLY_PADDING = 40;
  const FIELD_FLY_MAX_ZOOM = 11;
  const VOLVE_FLY_MAX_ZOOM = 14;

  // AI-ассистент (RAG): эндпоинт вопроса и файл стартовых подсказок.
  const ASK_ENDPOINT = '/api/documents/ask';
  const PROMPTS_URL = '/prompts.json';
  const CHAT_GREETING =
    'Здравствуйте! Я AI-ассистент GeoPulse. Спросите о месторождениях и лицензиях Норвежского шельфа, ' +
    'попросите прогноз по скважине, Excel-отчёт по Volve или проверьте остаток насоса в 1С. ' +
    'В ответах источники помечаются [Field/Heading], [БД GeoPulse] и [1С].';
  const CHAT_PENDING_TEXT = 'Думаю над ответом…';
  const CHAT_PENDING_RESTORED_TEXT =
    'Ответ не был получен: запрос прервался при переходе на другую страницу. Повторите вопрос.';

  // Ключи sessionStorage: состояние карты и чат переживают переход по вкладкам.
  const MAP_STATE_SESSION_KEY = 'geopulse.mapState';
  const LAYER_STATE_SESSION_KEY = 'geopulse.layerState';
  const SELECTION_SESSION_KEY = 'geopulse.selection';
  const CHAT_SESSION_KEY = 'geopulse.chat';

  const FALLBACK_CENTER = [0, 0];
  const FALLBACK_ZOOM = 2;

  let map;
  let chart;
  let fieldTotalOil = null;
  let selectedWell = null;
  let selectedMonthly = null;
  let introFinished = false;
  // Слои по скважинам: устье, линия траектории и забой — нужны для подсветки выбора.
  const wellLayers = new Map();
  // Скважины по wellId: список в панели не хранит ссылки на объекты DOM.
  const wellsById = new Map();
  // Помесячные данные по скважинам: сводка, список и график не ходят в API повторно.
  const monthlyByWell = new Map();
  const monthlyRequests = new Map();
  // Скважины в порядке API — в том же порядке строится список в панели.
  let orderedWells = [];
  // Токен выбора: ответ устаревшего запроса не должен перерисовать панель.
  let selectionToken = 0;
  // Данные на карте ещё скрыты (идёт вводный полёт) — клики по невидимым слоям игнорируем.
  let dataPending = true;
  // Автовыбор скважины с максимальной суммарной нефтью — один раз за загрузку страницы.
  let autoSelectDone = false;
  // Промис фоновой предзагрузки помесячных данных: автовыбор ждёт его, если полёт
  // закончился раньше, — панель не должна открываться пустой.
  let preloadPromise = Promise.resolve();
  // Вид карты до первого мобильного подгона куста под панель: закрытие панели
  // возвращает именно его (на десктопе переменная всегда null — поведение прежнее).
  let viewBeforePanelFit = null;
  // Токен отложенной подгонки: новый выбор или закрытие панели отменяют предыдущую,
  // чтобы запоздавший fitBounds не перебил актуальный вид карты.
  let panelFitToken = 0;
  // Момент окончания вертикального свайпа по нижнему листу: короткое время после
  // него click по рукоятке игнорируется (браузер шлёт его следом за жестом).
  let sheetDragEndedAt = 0;
  // Подгон куста под мобильный лист отложен до первого открытия панели: на
  // телефоне лист стартует развёрнутым, а вид карты фиксируется после вводного полёта.
  let mobilePanelFitPending = false;
  // Слои SODIR: слой Leaflet и чекбокс-переключатель. Лицензии, месторождения и
  // стволы включены по умолчанию (см. разметку), состояния сохраняются в sessionStorage.
  const sodirLayers = {
    licences: { layer: null, toggle: null },
    fields: { layer: null, toggle: null },
    wellbores: { layer: null, toggle: null, renderer: null }
  };
  // Точки стволов SODIR для попадания кликом: { lat, lng, latlng, layer }.
  // Canvas-рендерер не получает DOM-событий (pointer-events: none в style.css),
  // поэтому попадание по кружку считается по координатам, а не браузером.
  let wellboreIndex = [];
  // Слушатель клика по контейнеру карты ставится один раз — при сборке слоя стволов.
  let wellboreHitTestBound = false;
  // Индекс месторождений SODIR для сайдбара: { name, layer, properties }.
  let fieldIndex = [];
  // Индекс лицензий SODIR: { name, layer, properties } — нужен, чтобы после
  // возврата на вкладку подсветить тот же полигон лицензии.
  let licenceIndex = [];
  // Скважины Volve с валидными координатами — для пункта «Volve» в сайдбаре.
  let volveWells = [];
  // Элементы списка сайдбара (Volve + месторождения SODIR по алфавиту).
  let drawerEntries = [];
  // Выбранный объект SODIR (поле или ствол) для вкладки «Карточка».
  let selectedSodir = null;
  // Отложенное восстановление выбранного объекта после загрузки данных.
  let pendingSelection = null;
  let selectionRestored = false;
  let wellsDataReady = false;
  let sodirDataReady = false;
  // Активная вкладка сайдбара (по умолчанию AI-ассистент).
  let activeTab = 'ai';
  // Идёт ли запрос к AI-ассистенту.
  let chatPending = false;
  // История чата (переживает переход по страницам в рамках вкладки).
  let chatHistory = [];

  function el(id) {
    return document.getElementById(id);
  }

  function wellCaption(well) {
    return `Скважина ${well.name}`;
  }

  function monthLabel(monthly) {
    return monthKey(monthly.year, monthly.month);
  }

  function monthOrdinal(monthly) {
    return monthly.year * 12 + monthly.month;
  }

  function wellStats(monthly) {
    let oil = 0;
    let water = 0;
    let firstOilMonth = null;
    let lastOilMonth = null;
    let peakMonth = null;

    for (const month of monthly) {
      const monthOil = month.oilVolSum ?? 0;
      const monthWater = month.waterVolSum ?? 0;
      oil += monthOil;
      water += monthWater;

      if (monthOil > 0) {
        if (firstOilMonth === null || monthOrdinal(month) < monthOrdinal(firstOilMonth)) {
          firstOilMonth = month;
        }
        if (lastOilMonth === null || monthOrdinal(month) > monthOrdinal(lastOilMonth)) {
          lastOilMonth = month;
        }
        if (peakMonth === null || monthOil > (peakMonth.oilVolSum ?? 0)) {
          peakMonth = month;
        }
      }
    }

    return { oil, water, firstOilMonth, lastOilMonth, peakMonth };
  }

  function waterCutPct(oil, water) {
    const total = oil + water;
    return total > 0 ? (water / total) * 100 : 0;
  }

  function sharePct(oil, totalOil) {
    return totalOil > 0 ? (oil / totalOil) * 100 : 0;
  }

  // Бейджи типа скважины: OP (добывающая, Producer) и WI (нагнетательная,
  // Injector). Неизвестный тип не рисуем — API может не прислать поле.
  function wellTypeMeta(type) {
    const raw = String(type ?? '').trim().toUpperCase();
    if (raw === 'OP') {
      return { code: 'OP', label: 'Добывающая (Producer)', kind: 'op' };
    }
    if (raw === 'WI') {
      return { code: 'WI', label: 'Нагнетательная (Injector)', kind: 'wi' };
    }
    return null;
  }

  function wellTypeBadge(well) {
    const meta = wellTypeMeta(well && well.type);
    if (meta === null) {
      return '';
    }
    return `<span class="well-type-badge is-${meta.kind}">` +
      `${escapeHtml(meta.code)}</span>`;
  }

  // Отчёт по скважине адресуется кодом НПД — как и остальные ресурсы /api/wells.
  function reportUrl(well) {
    const wellCode = Number(well.npdWellBoreCode);
    return Number.isInteger(wellCode) && wellCode > 0 ? `/api/Reports/wells/${wellCode}.xlsx` : null;
  }

  // ------------------------------------------------------------------
  // Сводка скважины (правая панель)
  // ------------------------------------------------------------------
  // Поля сводки те же, что были в попапе Leaflet. Сам попап убран целиком —
  // вместе с позиционированием, анимацией и конфликтом autoPan с перелётом.
  function summaryRow(label, value) {
    return `<div class="summary-row"><dt>${escapeHtml(label)}</dt><dd>${value}</dd></div>`;
  }

  function summaryHtml(well, monthly) {
    const stats = Array.isArray(monthly) ? wellStats(monthly) : null;

    let rows = summaryRow('Месторождение', escapeHtml(well.field));

    if (well.tdTvd !== null && well.tdTvd !== undefined) {
      rows += summaryRow('Забой', `${formatNumber(well.tdTvd)} м`);
    }

    if (well.tdMd !== null && well.tdMd !== undefined) {
      rows += summaryRow('Длина ствола', `${formatNumber(well.tdMd)} м`);
    }

    rows += summaryRow(
      'Добыча нефти (суммарно)',
      stats === null ? '—' : `${formatNumber(stats.oil)} м³`
    );

    if (stats !== null) {
      const waterCut = stats.lastOilMonth === null
        ? '—'
        : `${formatNumber(waterCutPct(stats.lastOilMonth.oilVolSum ?? 0, stats.lastOilMonth.waterVolSum ?? 0))} %` +
          ` (${escapeHtml(monthLabel(stats.lastOilMonth))})`;

      const peak = stats.peakMonth === null
        ? '—'
        : `${formatNumber(stats.peakMonth.oilVolSum)} м³ (${escapeHtml(monthLabel(stats.peakMonth))})`;

      const period = stats.firstOilMonth === null || stats.lastOilMonth === null
        ? '—'
        : `${escapeHtml(monthLabel(stats.firstOilMonth))} — ${escapeHtml(monthLabel(stats.lastOilMonth))}`;

      const share = fieldTotalOil === null
        ? '—'
        : `${formatNumber(sharePct(stats.oil, fieldTotalOil))} %`;

      rows +=
        summaryRow('Добыча воды (суммарно)', `${formatNumber(stats.water)} м³`) +
        summaryRow('Обводнённость', waterCut) +
        summaryRow('Пик добычи нефти', peak) +
        summaryRow('Период добычи', period) +
        summaryRow('Доля в добыче месторождения', share);
    }

    const url = reportUrl(well);
    const report = url === null
      ? ''
      : `<a class="button summary-report" href="${url}">Скачать отчёт (Excel)</a>`;

    const typeMeta = wellTypeMeta(well.type);
    const badges = typeMeta === null
      ? ''
      : `<div class="well-badge-row">${wellTypeBadge(well)}` +
        `<span class="well-type-note">${escapeHtml(typeMeta.label)}</span></div>`;

    return `${badges}<dl class="summary-list">${rows}</dl>${report}`;
  }

  // Подпись забоя: MD последнего замера траектории. Значение берётся из данных,
  // ничего не досчитывается; без MD подпись не выдумывает глубину.
  function bottomholeLabel(md) {
    const value = Number(md);
    const text = Number.isFinite(value) && value > 0
      ? value.toLocaleString('ru-RU', { maximumFractionDigits: 0 })
      : '—';
    return `забой, ${text} м`;
  }
  function openPanel() {
    const panel = el('panel');
    if (panel === null) {
      return;
    }
    // Подгон карты нужен только при переходе «закрыто → открыто»: повторные вызовы
    // в рамках одного выбора (скелетон → график → ошибка) вид карты не двигают.
    const wasOpen = panel.classList.contains('open');
    // Любое открытие панели (выбор объекта, «Спросить AI», вкладка) разворачивает
    // свёрнутый нижний лист обратно на 76dvh.
    const wasCollapsed = panel.classList.contains('collapsed');

    panel.classList.add('open');
    panel.setAttribute('aria-hidden', 'false');
    if (wasCollapsed) {
      setSheetCollapsed(false);
    }
    syncPanelToggle();

    if (!wasOpen || mobilePanelFitPending) {
      mobilePanelFitPending = false;
      // На десктопе функция сразу выходит: панель не перекрывает куст.
      fitClusterAbovePanel();
    }
  }

  // На десктопе сайдбар всегда видим (CSS), поэтому закрытие касается только
  // мобильного нижнего листа: снимаем класс open и скрываем от вспомогательных технологий.
  function closePanel() {
    const panel = el('panel');
    if (panel === null) {
      return;
    }
    if (isMobileLayout()) {
      panel.classList.remove('open');
      panel.setAttribute('aria-hidden', 'true');
      restoreViewAfterPanel();
    }
    syncPanelToggle();
  }

  // ------------------------------------------------------------------
  // Мобильный нижний лист: сворачивание в полоску 56px и свайпы
  // ------------------------------------------------------------------
  // На ширине <= 768px панель — нижний лист 76dvh (style.css). Свёрнутое
  // состояние (класс collapsed) сдвигает лист вниз на calc(100% - 56px):
  // у края остаётся полоска с рукояткой и вкладками, карта сверху свободна.

  // Снимает inline-сдвиг пальца и режим перетаскивания: лист возвращается
  // к положению из CSS (развёрнут или свёрнут) плавным transition.
  function clearSheetDragOffset(panel) {
    if (panel.style) {
      panel.style.transform = '';
    }
    panel.classList.remove('dragging');
  }

  function setSheetCollapsed(collapsed) {
    const panel = el('panel');
    if (panel === null) {
      return;
    }
    clearSheetDragOffset(panel);
    if (collapsed) {
      panel.classList.add('collapsed');
    } else {
      panel.classList.remove('collapsed');
    }
    const handle = el('sheet-handle');
    if (handle !== null) {
      handle.setAttribute('aria-expanded', collapsed ? 'false' : 'true');
    }
  }

  // Разворачивает свёрнутый лист. Вызывается при переключении вкладок и
  // открытии панели; на десктопе и для скрытой панели ничего не делает.
  function expandSheet() {
    if (!isMobileLayout()) {
      return;
    }
    const panel = el('panel');
    if (panel === null || !panel.classList.contains('open')) {
      return;
    }
    if (panel.classList.contains('collapsed')) {
      setSheetCollapsed(false);
    }
  }

  // Свайп по рукоятке и шапке листа. Слушатели висят только на них, поэтому
  // прокрутка .chat-messages и .panel-scroll лист не тянет.
  function initSheetGestures() {
    const handle = el('sheet-handle');
    const head = el('panel-head');
    if (handle === null) {
      return;
    }
    const targets = head === null ? [handle] : [handle, head];
    let drag = null;

    // Полный ход листа вниз: от развёрнутой высоты до полоски 56px.
    function sheetMaxOffset(panel) {
      const height = Math.round(panel.offsetHeight || 0);
      return Math.max(0, height - SHEET_COLLAPSED_PEEK_PX);
    }

    function onStart(event) {
      if (!isMobileLayout()) {
        return;
      }
      const panel = el('panel');
      if (panel === null || !panel.classList.contains('open')) {
        return;
      }
      const touch = event && event.touches ? event.touches[0] : null;
      if (!touch) {
        return;
      }
      drag = { startY: touch.clientY, lastY: touch.clientY, moved: false, offset: 0 };
    }

    function onMove(event) {
      if (drag === null) {
        return;
      }
      const touch = event && event.touches ? event.touches[0] : null;
      if (!touch) {
        return;
      }
      const panel = el('panel');
      if (panel === null) {
        return;
      }
      const deltaY = touch.clientY - drag.startY;
      drag.lastY = touch.clientY;
      if (!drag.moved && Math.abs(deltaY) < SHEET_DRAG_START_PX) {
        return;
      }
      drag.moved = true;
      if (typeof event.preventDefault === 'function') {
        event.preventDefault();
      }
      const maxOffset = sheetMaxOffset(panel);
      if (maxOffset <= 0) {
        return;
      }
      // Стартовое положение: 0 у развёрнутого листа, maxOffset у свёрнутого.
      const base = panel.classList.contains('collapsed') ? maxOffset : 0;
      const offset = Math.min(maxOffset, Math.max(0, base + deltaY));
      drag.offset = offset;
      panel.classList.add('dragging');
      if (panel.style) {
        panel.style.transform = `translateY(${offset}px)`;
      }
    }

    function onEnd() {
      if (drag === null) {
        return;
      }
      const state = drag;
      drag = null;
      const panel = el('panel');
      if (panel === null) {
        return;
      }
      clearSheetDragOffset(panel);
      if (!state.moved) {
        // Это был тап: клики по вкладкам и рукоятке обрабатываются отдельно.
        return;
      }
      sheetDragEndedAt = Date.now();

      const collapsed = panel.classList.contains('collapsed');
      const deltaY = state.lastY - state.startY;
      const maxOffset = sheetMaxOffset(panel);
      if (collapsed) {
        const shouldExpand = deltaY < -SHEET_SWIPE_THRESHOLD_PX ||
          (maxOffset > 0 && state.offset < maxOffset * 0.75);
        if (shouldExpand) {
          expandSheet();
        }
      } else {
        const shouldCollapse = deltaY > SHEET_SWIPE_THRESHOLD_PX ||
          (maxOffset > 0 && state.offset > maxOffset * 0.3);
        if (shouldCollapse) {
          setSheetCollapsed(true);
        }
      }
    }

    for (const target of targets) {
      target.addEventListener('touchstart', onStart, { passive: true });
      target.addEventListener('touchmove', onMove, { passive: false });
      target.addEventListener('touchend', onEnd);
      target.addEventListener('touchcancel', onEnd);
    }

    // Тап по рукоятке переключает состояние листа.
    handle.addEventListener('click', () => {
      if (!isMobileLayout() || Date.now() - sheetDragEndedAt < SHEET_CLICK_SUPPRESS_MS) {
        return;
      }
      const panel = el('panel');
      if (panel === null) {
        return;
      }
      if (panel.classList.contains('collapsed')) {
        expandSheet();
      } else {
        setSheetCollapsed(true);
      }
    });
  }

  // Мобильная кнопка открытия панели видна только когда нижний лист свёрнут.
  function syncPanelToggle() {
    const toggle = el('panel-toggle');
    const panel = el('panel');
    if (toggle === null || panel === null) {
      return;
    }
    toggle.hidden = panel.classList.contains('open') || !isMobileLayout();
  }

  // ------------------------------------------------------------------
  // Вкладки сайдбара и карточка объекта
  // ------------------------------------------------------------------

  function activateTab(kind) {
    const cardTab = el('tab-card');
    const aiTab = el('tab-ai');
    const cardPane = el('tab-card-pane');
    const aiPane = el('tab-ai-pane');
    if (cardTab === null || aiTab === null || cardPane === null || aiPane === null) {
      return;
    }
    const showCard = kind === 'card';
    activeTab = showCard ? 'card' : 'ai';
    cardTab.classList.toggle('active', showCard);
    aiTab.classList.toggle('active', !showCard);
    cardTab.setAttribute('aria-selected', showCard ? 'true' : 'false');
    aiTab.setAttribute('aria-selected', showCard ? 'false' : 'true');
    cardPane.hidden = !showCard;
    aiPane.hidden = showCard;
    if (showCard) {
      resizeChartSoon();
    }
    // Переключение вкладок на телефоне разворачивает свёрнутый нижний лист.
    expandSheet();
  }

  // График мог инициализироваться на скрытой вкладке (автовыбор без переключения) —
  // после показа «Карточки» пересчитываем его размер под контейнер.
  function resizeChartSoon() {
    if (!chart || typeof chart.resize !== 'function') {
      return;
    }
    const run = () => {
      if (chart && typeof chart.resize === 'function') {
        chart.resize();
      }
    };
    if (typeof requestAnimationFrame === 'function') {
      requestAnimationFrame(run);
    } else {
      setTimeout(run, 0);
    }
  }

  function setChartVisible(visible) {
    const block = el('chart-block');
    if (block !== null) {
      block.hidden = !visible;
    }
  }

  function setCardEmpty(visible) {
    const empty = el('card-empty');
    if (empty !== null) {
      empty.hidden = !visible;
    }
  }

  function setAskButtonVisible(visible) {
    const button = el('ask-ai');
    if (button !== null) {
      button.hidden = !visible;
    }
  }

  function hideSodirDetails() {
    const details = el('sodir-details');
    if (details !== null) {
      details.hidden = true;
      details.innerHTML = '';
    }
  }

  function showCardEmpty() {
    el('panel-title').textContent = 'Карточка';
    disposeChart();
    showPanelSkeleton(false);
    clearSummary();
    hideSodirDetails();
    setChartVisible(false);
    setCardEmpty(true);
    setAskButtonVisible(false);
  }

  function showWellCardShell(switchTab) {
    setCardEmpty(false);
    hideSodirDetails();
    setChartVisible(true);
    setAskButtonVisible(true);
    if (switchTab !== false) {
      activateTab('card');
    }
  }

  function sodirDetailsHtml(type, properties) {
    const props = properties || {};
    let rows;
    if (type === 'licence') {
      rows = summaryRow('Лицензия', escapeHtml(props.name || '—')) +
        summaryRow('Статус', escapeHtml(props.status || '—')) +
        summaryRow('Район', escapeHtml(props.mainArea || '—')) +
        summaryRow('Фаза', escapeHtml(props.phaseCurrent || '—'));
    } else if (type === 'field') {
      rows = summaryRow('Месторождение', escapeHtml(props.fieldName || '—')) +
        summaryRow('Статус', escapeHtml(props.currentActivityStatus || '—')) +
        summaryRow('Район', escapeHtml(props.mainArea || '—')) +
        summaryRow('Углеводороды', escapeHtml(props.hcType || '—'));
    } else {
      rows = summaryRow('Ствол', escapeHtml(props.wellboreName || '—')) +
        summaryRow('Месторождение', escapeHtml(props.fieldName || '—')) +
        summaryRow('Назначение', escapeHtml(props.purpose || '—')) +
        summaryRow('Код НПД', escapeHtml(props.npdidWellbore || '—'));
    }

    // Внешние ссылки на карту SODIR намеренно не выводим: карточка объекта
    // и так открывает всю информацию внутри GeoPulse.
    return `<dl class="summary-list">${rows}</dl>`;
  }

  function sodirCardTitle(type, properties) {
    const props = properties || {};
    if (type === 'licence') {
      return `Лицензия ${props.name || ''}`.trim();
    }
    if (type === 'field') {
      return `Месторождение ${props.fieldName || ''}`.trim();
    }
    return `Ствол ${props.wellboreName || ''}`.trim();
  }

  function showSodirCard(type, properties, options) {
    const props = properties || {};
    el('panel-title').textContent = sodirCardTitle(type, props);
    el('panel-error').hidden = true;
    disposeChart();
    showPanelSkeleton(false);
    clearSummary();
    setChartVisible(false);
    setCardEmpty(false);
    const details = el('sodir-details');
    if (details !== null) {
      details.innerHTML = sodirDetailsHtml(type, props);
      details.hidden = false;
    }
    setAskButtonVisible(true);
    openPanel();
    // Автоматическое восстановление выбранного объекта после перезагрузки
    // наполняет карточку, но не уводит с вкладки «AI-ассистент».
    if (!options || options.switchTab !== false) {
      activateTab('card');
    }
  }

  function initSidebar() {
    const cardTab = el('tab-card');
    const aiTab = el('tab-ai');
    if (cardTab !== null) {
      cardTab.addEventListener('click', () => activateTab('card'));
    }
    if (aiTab !== null) {
      aiTab.addEventListener('click', () => activateTab('ai'));
    }

    const askButton = el('ask-ai');
    if (askButton !== null) {
      askButton.addEventListener('click', askAiAboutObject);
    }

    const panelToggle = el('panel-toggle');
    if (panelToggle !== null) {
      panelToggle.addEventListener('click', () => {
        const panel = el('panel');
        if (panel === null) {
          return;
        }
        if (panel.classList.contains('open')) {
          closePanel();
        } else {
          activateTab('ai');
          openPanel();
        }
      });
    }

    activateTab('ai');
    showCardEmpty();
    initSheetGestures();
    syncPanelToggle();
  }

  function showPanelSkeleton(visible) {
    const skeleton = el('chart-skeleton');
    if (skeleton !== null) {
      skeleton.hidden = !visible;
    }
  }

  function showSummary(well, monthly) {
    const summary = el('well-summary');
    if (summary === null) {
      return;
    }

    summary.innerHTML = summaryHtml(well, monthly);
    summary.hidden = false;
  }

  function clearSummary() {
    const summary = el('well-summary');
    if (summary === null) {
      return;
    }

    summary.innerHTML = '';
    summary.hidden = true;
  }

  // Освобождаем график перед новой отрисовкой: второй init на том же DOM ECharts
  // считает ошибкой и пишет предупреждение в консоль.
  function disposeChart() {
    if (chart) {
      chart.dispose();
      chart = null;
    }
  }

  // Состояние «добыча грузится»: старый график убираем, показываем скелетон.
  function preparePanelLoading(well) {
    el('panel-title').textContent = wellCaption(well);
    el('panel-error').hidden = true;
    openPanel();
    disposeChart();
    showPanelSkeleton(true);
  }

  function showChart(well, monthly) {
    el('panel-title').textContent = `${wellCaption(well)} — ${well.field}`;
    el('panel-error').hidden = true;
    openPanel();

    disposeChart();

    const token = selectionToken;
    const labels = monthly.map(monthLabel);
    const oil = monthly.map((m) => m.oilVolSum ?? 0);
    const water = monthly.map((m) => m.waterVolSum ?? 0);

    return whenFontsReady().then(() => {
      // Пока ждали шрифты, могли выбрать другую скважину — иначе два init на одном DOM.
      if (token !== selectionToken) {
        return;
      }

      disposeChart();
      chart = echarts.init(el('chart'));
      chart.setOption(lineChartOption(
        labels,
        [
          lineSeries('Нефть, м³', oil, PALETTE.oil, { area: true }),
          lineSeries('Вода, м³', water, PALETTE.water)
        ],
        { yName: 'м³' }
      ));

      showPanelSkeleton(false);
    });
  }

  function showPanelError(well, error) {
    el('panel-title').textContent = wellCaption(well);
    el('panel-error').textContent =
      'Не удалось загрузить добычу: ' + (error && error.message ? error.message : error);
    el('panel-error').hidden = false;
    showPanelSkeleton(false);
    openPanel();
  }

  // ------------------------------------------------------------------
  // Выбор скважины: подсветка на карте, сводка и график в панели
  // ------------------------------------------------------------------

  // Устье: выбранное — бирюзовая заливка в белой обводке. С зума 14 маркеры
  // уменьшаются: в плотном кусте крупные кружки сливаются в одно пятно.
  function styleWellhead(marker, selected) {
    if (!marker) {
      return;
    }

    const compact = map.getZoom() >= WELLHEAD_COMPACT_MIN_ZOOM;
    const radius = compact ? WELLHEAD_RADIUS_COMPACT : WELLHEAD_RADIUS;

    if (selected) {
      marker.setStyle({
        radius,
        color: WELLHEAD_STROKE_COLOR,
        weight: WELLHEAD_ACTIVE_WEIGHT,
        fillColor: SELECTION_COLOR,
        fillOpacity: SELECTION_FILL_OPACITY
      });
      return;
    }

    marker.setStyle({
      radius,
      color: WELLHEAD_STROKE_COLOR,
      weight: compact ? WELLHEAD_IDLE_WEIGHT_COMPACT : WELLHEAD_IDLE_WEIGHT,
      fillColor: WELLHEAD_FILL_COLOR,
      fillOpacity: WELLHEAD_FILL_OPACITY
    });
  }

  // Траектория выбранной скважины: бирюзовая линия на 1 px толще, забой — бирюзовый.
  function styleTrajectory(entry, selected) {
    const trajectory = entry === undefined || entry === null ? null : entry.trajectory;
    if (!trajectory) {
      return;
    }

    if (trajectory.core) {
      trajectory.core.setStyle(selected
        ? {
            color: SELECTION_COLOR,
            weight: TRAJECTORY_CORE_WEIGHT + SELECTION_LINE_WEIGHT_BONUS,
            opacity: 1
          }
        : {
            color: TRAJECTORY_COLOR,
            weight: TRAJECTORY_CORE_WEIGHT,
            opacity: TRAJECTORY_CORE_OPACITY
          });
    }

    if (trajectory.edge) {
      trajectory.edge.setStyle({ color: selected ? SELECTION_EDGE_COLOR : TRAJECTORY_EDGE_COLOR });
    }

    if (trajectory.bottom) {
      trajectory.bottom.setStyle(selected
        ? { color: SELECTION_COLOR, opacity: 1 }
        : { color: BOTTOMHOLE_COLOR, opacity: BOTTOMHOLE_OPACITY });
    }
  }

  function highlightWell(wellId, selected) {
    const entry = wellLayers.get(wellId);
    if (!entry) {
      return;
    }

    styleWellhead(entry.marker, selected);
    styleTrajectory(entry, selected);
  }

  // Единая точка входа для кликов по устью, линии, забою и по строке списка.
  // Повторный клик по той же скважине снимает выбор.
  function toggleWellSelection(well) {
    if (dataPending) {
      // Данные ещё скрыты вводным перелётом — невидимые слои выбирать нельзя.
      return;
    }

    if (selectedWell !== null && selectedWell.wellId === well.wellId) {
      clearSelection();
      return;
    }

    selectWell(well);
  }

  // Крестик в шапке панели: снимает выбор и прячет панель до следующего выбора.
  function clearSelection() {
    if (selectedWell !== null) {
      highlightWell(selectedWell.wellId, false);
    }
    clearSodirHighlight();

    selectedWell = null;
    selectedMonthly = null;
    selectedSodir = null;
    selectionToken += 1;

    el('panel-error').hidden = true;
    showCardEmpty();
    syncWellListSelection();
    closePanel();
    persistSelection();
  }

  async function selectWell(well, options) {
    const switchTab = !options || options.switchTab !== false;
    if (selectedWell !== null) {
      highlightWell(selectedWell.wellId, false);
    }
    if (selectedSodir !== null) {
      clearSodirHighlight();
      selectedSodir = null;
    }

    selectedWell = well;
    selectedMonthly = null;
    // Подсветка не ждёт сети: выбор на карте виден сразу.
    highlightWell(well.wellId, true);
    syncWellListSelection();
    showWellCardShell(switchTab);
    persistSelection();

    const token = ++selectionToken;

    if (isMonthlyLoaded(well.wellId)) {
      el('panel-title').textContent = `${wellCaption(well)} — ${well.field}`;
      el('panel-error').hidden = true;
      openPanel();
    } else {
      preparePanelLoading(well);
    }

    try {
      const monthly = await loadMonthly(well);
      if (token !== selectionToken) {
        return;
      }

      selectedMonthly = monthly;
      showSummary(well, monthly);
      renderWellList();
      await showChart(well, monthly);
    } catch (error) {
      if (token !== selectionToken) {
        return;
      }

      // Сводка полезна и без помесячных данных: месторождение, забой, длина ствола.
      showSummary(well, null);
      renderWellList();
      showPanelError(well, error);
    }
  }

  async function loadFieldTotalOil() {
    try {
      const summary = await fetchJson('/api/Analytics/summary');
      fieldTotalOil = summary.totalOilVol ?? null;
    } catch (error) {
      console.warn('Не удалось загрузить суммарную добычу месторождения', error);
    }
  }

  function isMonthlyLoaded(wellId) {
    return Array.isArray(monthlyByWell.get(wellId));
  }

  // Один запрос на скважину: предзагрузка списка и выбор делят его.
  function loadMonthly(well) {
    if (isMonthlyLoaded(well.wellId)) {
      return Promise.resolve(monthlyByWell.get(well.wellId));
    }

    const pending = monthlyRequests.get(well.wellId);
    if (pending !== undefined) {
      return pending;
    }

    const request = fetchJson(`/api/Analytics/monthly?wellId=${well.wellId}`)
      .then((monthly) => {
        monthlyByWell.set(well.wellId, monthly);
        monthlyRequests.delete(well.wellId);
        return monthly;
      })
      .catch((error) => {
        monthlyRequests.delete(well.wellId);
        throw error;
      });

    monthlyRequests.set(well.wellId, request);
    return request;
  }

  function wellOilText(wellId) {
    const monthly = monthlyByWell.get(wellId);
    if (!Array.isArray(monthly)) {
      return '—';
    }

    return `${formatNumber(wellStats(monthly).oil)} м³`;
  }

  // Список всех скважин в панели. Устья куста лежат в пятне ~10 м и на доступных
  // зумах физически не разлепляются — список даёт гарантированный доступ к каждой.
  function renderWellList() {
    const list = el('well-list');
    if (list === null) {
      return;
    }

    list.innerHTML = orderedWells.map((well) => {
      const wellId = Number(well.wellId);
      if (!Number.isInteger(wellId)) {
        return '';
      }

      return `<li><button type="button" class="well-row" data-well-id="${wellId}" aria-pressed="false">` +
        `<span class="well-row-name">${wellTypeBadge(well)}` +
        `<span class="well-row-label">${escapeHtml(well.name)}</span></span>` +
        `<span class="well-row-value">${wellOilText(wellId)}</span>` +
        `</button></li>`;
    }).join('');

    syncWellListSelection();
  }

  // Выбранная строка подсвечивается: состояние обновляем без перерисовки списка.
  function syncWellListSelection() {
    const list = el('well-list');
    if (list === null || typeof list.querySelectorAll !== 'function') {
      return;
    }

    const activeId = selectedWell === null ? null : String(selectedWell.wellId);
    const rows = list.querySelectorAll('[data-well-id]');
    for (const row of rows) {
      const isActive = row.getAttribute('data-well-id') === activeId;
      row.setAttribute('aria-pressed', isActive ? 'true' : 'false');
    }
  }

  function bindWellList() {
    const list = el('well-list');
    if (list === null || typeof list.addEventListener !== 'function') {
      return;
    }

    list.addEventListener('click', (event) => {
      const target = event.target;
      const row = target !== null && target !== undefined && typeof target.closest === 'function'
        ? target.closest('[data-well-id]')
        : null;
      if (row === null) {
        return;
      }

      const well = wellsById.get(Number(row.getAttribute('data-well-id')));
      if (well !== undefined) {
        toggleWellSelection(well);
      }
    });
  }

  // Фоновая предзагрузка: показатель в списке и доля месторождения считаются сразу.
  // Выбор скважины ждёт тот же промис, поэтому дублей запросов нет.
  async function preloadMonthly(located) {
    await loadFieldTotalOil();

    // Суммарная добыча месторождения пришла позже выбора — обновляем долю в сводке.
    if (selectedWell !== null && Array.isArray(selectedMonthly)) {
      showSummary(selectedWell, selectedMonthly);
    }

    // Батчи по MONTHLY_REQUEST_LIMIT: отказ одной скважины гасится локально и не
    // мешает остальным (preloadPromise при этом не отклоняется).
    await mapLimit(located, MONTHLY_REQUEST_LIMIT, (well) =>
      loadMonthly(well).catch((error) => {
        console.warn(`Помесячные данные ${wellCaption(well)} не загружены`, error);
      }));

    renderWellList();
  }

  // Скважина с максимальной суммарной нефтью среди добывающих: нулевую добычу
  // пропускаем (в списке есть, например, нагнетательная 15/9-F-4 с 0 м³),
  // при равенстве берём первую по алфавиту.
  function pickTopProducingWell(located) {
    let best = null;
    let bestOil = 0;

    for (const well of located) {
      const monthly = monthlyByWell.get(well.wellId);
      if (!Array.isArray(monthly)) {
        continue;
      }

      const oil = wellStats(monthly).oil;
      if (!(oil > 0)) {
        continue;
      }

      const better = best === null ||
        oil > bestOil ||
        (oil === bestOil && String(well.name) < String(best.name));

      if (better) {
        best = well;
        bestOil = oil;
      }
    }

    return best;
  }

  // Автовыбор после прилёта (или сразу после финального вида без полёта). Помесячные
  // данные к этому моменту обычно уже загружены фоном; если нет — ждём их, чтобы
  // панель не открылась пустой.
  function requestAutoSelect(located) {
    if (autoSelectDone) {
      return;
    }

    autoSelectDone = true;
    preloadPromise
      .then(() => {
        // Пользователь успел выбрать скважину сам или восстановлен сохранённый
        // выбор — его не перебиваем.
        if (selectedWell !== null || selectedSodir !== null || pendingSelection !== null) {
          return undefined;
        }

        const best = pickTopProducingWell(located);
        if (best === null) {
          return undefined;
        }

        // Автовыбор при старте не должен уводить с вкладки «AI-ассистент»:
        // карточка наполняется, но активная вкладка остаётся прежней.
        return selectWell(best, { switchTab: false });
      })
      .catch((error) => {
        console.warn('Автовыбор скважины не выполнен', error);
      });
  }
  function toFiniteNumber(value) {
    if (value === null || value === undefined) {
      return null;
    }

    if (typeof value === 'string' && value.trim() === '') {
      return null;
    }

    const number = Number(value);
    return Number.isFinite(number) ? number : null;
  }

  function safeLatLng(latitude, longitude) {
    const lat = toFiniteNumber(latitude);
    const lon = toFiniteNumber(longitude);

    if (lat === null || lon === null) {
      return null;
    }

    if (Math.abs(lat) > 90 || Math.abs(lon) > 180) {
      return null;
    }

    return [lat, lon];
  }

  // Замеры приходят из /api/wells/{npdWellBoreCode}/trajectory уже в WGS84.
  async function fetchTrajectoryPoints(well) {
    const points = await fetchJson(`/api/wells/${well.npdWellBoreCode}/trajectory`);
    if (!Array.isArray(points)) {
      return [];
    }

    const valid = [];
    for (const point of points) {
      const latlng = safeLatLng(point.latitude, point.longitude);
      if (latlng === null) {
        continue;
      }

      valid.push({ md: Number(point.md) || 0, latlng });
    }

    return valid.sort((a, b) => a.md - b.md);
  }

  function buildTrajectoryLayer(well, points) {
    if (points.length === 0) {
      return null;
    }

    const layer = L.layerGroup();
    const trajectory = { core: null, edge: null, bottom: null };
    // Все три объекта скважины выбирают её: устье, линия и забой.
    const select = () => toggleWellSelection(well);

    if (points.length >= 2) {
      const latlngs = points.map((point) => point.latlng);

      // Тонкая тёмно-янтарная обводка: держит линию читаемой на светлых тайлах,
      // но, в отличие от прежнего glow, не расплывается грязным пятном.
      trajectory.edge = L.polyline(latlngs, {
        pane: TRAJECTORY_PANE,
        color: TRAJECTORY_EDGE_COLOR,
        weight: TRAJECTORY_EDGE_WEIGHT,
        opacity: 1,
        interactive: false
      }).addTo(layer);

      // Тонкая основная линия — единственный интерактивный элемент линии:
      // клик по широкой обводке выбирал бы скважину случайно.
      trajectory.core = L.polyline(latlngs, {
        pane: TRAJECTORY_PANE,
        color: TRAJECTORY_COLOR,
        weight: TRAJECTORY_CORE_WEIGHT,
        opacity: TRAJECTORY_CORE_OPACITY
      }).addTo(layer);
      trajectory.core.on('click', select);
      trajectory.core.bindPopup(() => volveWellPopupHtml(well), {
        className: 'gp-popup',
        maxWidth: 320
      });
    }

    // Забой — незалитый кружок в последней точке траектории (по MD) с подписью MD.
    // Панель забоев ниже панели линий: при пересечении клик достаётся линии.
    const last = points[points.length - 1];
    trajectory.bottom = L.circleMarker(last.latlng, {
      pane: BOTTOMHOLE_PANE,
      radius: BOTTOMHOLE_RADIUS,
      color: BOTTOMHOLE_COLOR,
      weight: BOTTOMHOLE_WEIGHT,
      opacity: BOTTOMHOLE_OPACITY,
      fill: false
    }).addTo(layer);
    trajectory.bottom.bindTooltip(bottomholeLabel(last.md), {
      className: 'bottomhole-label',
      direction: 'right',
      permanent: true,
      interactive: false,
      opacity: 1,
      offset: L.point(BOTTOMHOLE_LABEL_OFFSET_X, 0)
    });
    trajectory.bottom.on('click', select);
    trajectory.bottom.bindPopup(() => volveWellPopupHtml(well), {
      className: 'gp-popup',
      maxWidth: 320
    });

    const entry = wellLayers.get(well.wellId) || { well, marker: null };
    entry.trajectory = trajectory;
    wellLayers.set(well.wellId, entry);

    // Скважину могли выбрать до прихода траектории — подсветка применяется сразу.
    if (selectedWell !== null && selectedWell.wellId === well.wellId) {
      styleTrajectory(entry, true);
    }

    return layer;
  }

  // Guard на одну скважину: запрос и построение слоя завёрнуты в try/catch,
  // чтобы сбой одной скважины не мешал остальным.
  async function loadTrajectoryLayer(well) {
    try {
      const points = await fetchTrajectoryPoints(well);
      return buildTrajectoryLayer(well, points);
    } catch (error) {
      console.warn(`Траектория ${wellCaption(well)} не добавлена`, error);
      return null;
    }
  }

  // Устье — янтарный круг с белой обводкой (соседние точки не сливаются в пятно).
  // Подпись — постоянный tooltip справа; показывается с зума WELL_LABEL_MIN_ZOOM.
  // Клик по устью выбирает скважину — у маркера высший приоритет клика.
  function addWellheadMarker(well, labelOffsetY) {
    try {
      const latlng = safeLatLng(well.latitude, well.longitude);
      if (latlng === null) {
        console.warn(`Устье ${wellCaption(well)} пропущено: некорректные координаты`, well.latitude, well.longitude);
        return null;
      }

      const compact = map.getZoom() >= WELLHEAD_COMPACT_MIN_ZOOM;
      const marker = L.circleMarker(latlng, {
        radius: compact ? WELLHEAD_RADIUS_COMPACT : WELLHEAD_RADIUS,
        color: WELLHEAD_STROKE_COLOR,
        weight: compact ? WELLHEAD_IDLE_WEIGHT_COMPACT : WELLHEAD_IDLE_WEIGHT,
        fillColor: WELLHEAD_FILL_COLOR,
        fillOpacity: WELLHEAD_FILL_OPACITY
      });
      marker.bindTooltip(well.name, {
        className: 'well-label',
        direction: 'right',
        permanent: true,
        interactive: false,
        opacity: 1,
        offset: L.point(WELL_LABEL_OFFSET_X, labelOffsetY)
      });
      marker.bindPopup(() => volveWellPopupHtml(well), {
        className: 'gp-popup',
        maxWidth: 320
      });
      marker.on('click', () => toggleWellSelection(well));
      marker.addTo(map);

      return marker;
    } catch (error) {
      console.warn('Устье не добавлено', well, error);
      return null;
    }
  }

  // Зум меняет и подписи, и размер устьев: с 14 маркеры уменьшаются, иначе плотный
  // куст сливается в одно пятно. Подписи устьев — с WELL_LABEL_MIN_ZOOM.
  function syncZoomLayers() {
    const showWellLabels = map.getZoom() >= WELL_LABEL_MIN_ZOOM;

    wellLayers.forEach((entry) => {
      const selected = selectedWell !== null && selectedWell.wellId === entry.well.wellId;
      styleWellhead(entry.marker, selected);

      if (!entry.marker) {
        return;
      }

      if (showWellLabels) {
        entry.marker.openTooltip();
      } else {
        entry.marker.closeTooltip();
      }
    });

    syncBottomholeLabels();
  }

  // Подписи забоев («забой, NNNN м») — с зума BOTTOMHOLE_LABEL_MIN_ZOOM.
  function syncBottomholeLabels() {
    const show = map.getZoom() >= BOTTOMHOLE_LABEL_MIN_ZOOM;

    wellLayers.forEach((entry) => {
      const bottom = entry.trajectory ? entry.trajectory.bottom : null;
      if (!bottom) {
        return;
      }

      if (show) {
        bottom.openTooltip();
      } else {
        bottom.closeTooltip();
      }
    });
  }

  function computeCluster(located) {
    const bounds = L.latLngBounds([]);
    for (const well of located) {
      const latlng = safeLatLng(well.latitude, well.longitude);
      if (latlng !== null) {
        bounds.extend(latlng);
      }
    }
    return bounds;
  }

  function applyFinalView(located) {
    const bounds = computeCluster(located);
    if (bounds.isValid()) {
      map.setView(bounds.getCenter(), INTRO_TARGET_ZOOM);
    } else {
      map.setView(FALLBACK_CENTER, FALLBACK_ZOOM);
    }
  }

  // ------------------------------------------------------------------
  // Мобильный режим: куст в видимой части карты над панелью скважины
  // ------------------------------------------------------------------
  // Панель на телефоне — нижний лист высотой 76dvh (style.css), поэтому центр
  // карты для куста смещён вверх: отступ снизу равен фактической высоте панели.

  // Тот же медиазапрос, что и у CSS-правила панели. Без matchMedia (старые
  // окружения, node-заглушки теста) считаем, что десктоп — поведение не меняется.
  function isMobileLayout() {
    if (typeof window.matchMedia !== 'function') {
      return false;
    }
    try {
      return window.matchMedia(MOBILE_LAYOUT_QUERY).matches;
    } catch (error) {
      return false;
    }
  }

  // Границы куста: устья (computeCluster) плюс уже построенные линии траекторий.
  // Забои уходят от устьев на юго-восток — без линий край видимой полосы обрезал бы стволы.
  function clusterBounds() {
    const bounds = computeCluster(orderedWells);

    wellLayers.forEach((entry) => {
      const trajectory = entry.trajectory === undefined ? null : entry.trajectory;
      const core = trajectory === null ? null : trajectory.core;
      if (core === null || typeof core.getBounds !== 'function') {
        return;
      }
      try {
        bounds.extend(core.getBounds());
      } catch (error) {
        console.warn('Границы траектории не добавлены к кусту', error);
      }
    });

    return bounds;
  }

  // Высота части карты, которую закрывает панель, в пикселях: берём фактический
  // offsetHeight из раскладки (76dvh считается браузером, включая адресную строку).
  function panelOverlapHeight() {
    const panel = el('panel');
    if (panel === null || panel === undefined) {
      return 0;
    }
    // Свёрнутый лист закрывает только полоску у нижнего края.
    if (isMobileLayout() && panel.classList.contains('collapsed')) {
      return SHEET_COLLAPSED_PEEK_PX;
    }
    return Math.round(panel.offsetHeight || 0);
  }

  // Опции подгона куста: отступ снизу равен фактической высоте панели, поэтому
  // bounds попадает в видимую полосу над ней. Выше вводного зума не приближаем:
  // без линий траекторий (они приходят каскадом) bounds устьев — пятно ~10 м,
  // и fitBounds ушёл бы в глубину.
  function panelFitOptions(overlap, animate) {
    return {
      paddingTopLeft: [PANEL_FIT_PADDING_PX, PANEL_FIT_PADDING_PX],
      paddingBottomRight: [PANEL_FIT_PADDING_PX, overlap + PANEL_FIT_PADDING_PX],
      maxZoom: INTRO_TARGET_ZOOM,
      animate: animate
    };
  }

  // Куст целиком умещается в полосе карты над панелью? Проверка публичным API
  // Leaflet (latLngToContainerPoint), без ручных сдвигов в пикселях.
  function clusterFitsAbovePanel(bounds, overlap) {
    const size = map.getSize();
    const southWest = map.latLngToContainerPoint(bounds.getSouthWest());
    const northEast = map.latLngToContainerPoint(bounds.getNorthEast());
    const left = Math.min(southWest.x, northEast.x);
    const right = Math.max(southWest.x, northEast.x);
    const top = Math.min(southWest.y, northEast.y);
    const bottom = Math.max(southWest.y, northEast.y);

    return left >= 0 && top >= 0 && right <= size.x && bottom <= size.y - overlap;
  }

  // Подгон куста в видимую полосу над панелью. Только для мобильной ширины:
  // на десктопе функция выходит сразу, поэтому вид карты там прежний.
  function fitClusterAbovePanel() {
    if (!isMobileLayout()) {
      return;
    }

    const bounds = clusterBounds();
    if (!bounds.isValid()) {
      return;
    }

    // Вид до первого подгона: закрытие панели вернёт карту именно сюда.
    if (viewBeforePanelFit === null) {
      viewBeforePanelFit = { center: map.getCenter(), zoom: map.getZoom() };
    }

    panelFitToken += 1;
    const token = panelFitToken;
    const bottom = panelOverlapHeight();

    // Панель показывается сменой display без перехода, но размер контейнера
    // Leaflet читает после раскладки — иначе fitBounds посчитает по старому виду.
    setTimeout(() => {
      // За время ожидания панель могли закрыть или выбрать другую скважину.
      if (token !== panelFitToken || !isMobileLayout()) {
        return;
      }

      // Вводный flyTo мог ещё не доехать (страховочный таймер обгоняет анимацию
      // на медленном устройстве): без stop() остаток полёта перебил бы подгон.
      map.stop();
      map.invalidateSize();
      map.fitBounds(bounds, panelFitOptions(bottom, true));

      // Прерванная анимация зума Leaflet возвращает свой прежний вид уже после
      // fitBounds. Если куст не оказался над панелью — повторяем подгон один раз,
      // уже без анимации (иначе карта осталась бы с кустом под панелью).
      setTimeout(() => {
        if (token !== panelFitToken || !isMobileLayout()) {
          return;
        }
        if (clusterFitsAbovePanel(bounds, bottom)) {
          return;
        }

        map.invalidateSize();
        map.fitBounds(bounds, panelFitOptions(bottom, false));
      }, PANEL_FIT_RETRY_MS);
    }, PANEL_FIT_DELAY_MS);
  }

  // Закрытие панели: карта возвращается к виду, сохранённому перед подгоном.
  // Если подгона не было (десктоп), ничего не происходит.
  function restoreViewAfterPanel() {
    // Отменяем ещё не выполненный подгон: иначе он сработает после закрытия.
    panelFitToken += 1;

    if (viewBeforePanelFit === null) {
      return;
    }

    const view = viewBeforePanelFit;
    viewBeforePanelFit = null;

    // Панель скрыта — Leaflet должен прочитать контейнер заново, затем прежний вид.
    map.invalidateSize();
    map.setView(view.center, view.zoom);
  }

  function flyToCluster(located) {
    const bounds = computeCluster(located);
    if (!bounds.isValid()) {
      map.setView(FALLBACK_CENTER, FALLBACK_ZOOM);
      return;
    }

    try {
      // ВАЖНО: у Leaflet flyTo опция duration — в секундах, не в миллисекундах.
      // Передача 2600 «как мс» растягивает полёт на 43 минуты: карта кажется застывшей.
      map.flyTo(bounds.getCenter(), INTRO_TARGET_ZOOM, {
        duration: INTRO_DURATION_MS / 1000
      });
    } catch (error) {
      console.warn('Вводный перелёт не выполнен', error);
      map.setView(bounds.getCenter(), INTRO_TARGET_ZOOM);
    }
  }

  // Каскадная отрисовка траекторий: данные всех скважин грузятся параллельно, а слои
  // добавляются по одному за кадр через requestAnimationFrame — без reflow-шторма
  // (каждый addTo заставляет Leaflet перерисовать SVG-слой).
  // Выполняется один раз за сессию — guard introFinished защищает от повторного запуска.
  function drawTrajectoriesCascade(list) {
    if (introFinished) {
      return;
    }
    introFinished = true;

    const pending = list.map((well, index) =>
      loadTrajectoryLayer(well).then((layer) => ({ index, layer })));

    Promise.all(pending)
      .then((results) => {
        const layers = results
          .sort((a, b) => a.index - b.index)
          .map((item) => item.layer)
          .filter((layer) => layer !== null);
        addLayersInFrames(layers);
      })
      .catch((error) => {
        console.warn('Траектории не построены', error);
      });
  }

  function now() {
    return typeof performance !== 'undefined' && typeof performance.now === 'function'
      ? performance.now()
      : Date.now();
  }

  function nextFrame(callback) {
    if (typeof requestAnimationFrame === 'function') {
      requestAnimationFrame(callback);
      return;
    }
    setTimeout(() => callback(now()), 16);
  }

  // Слои добавляются не чаще одного за кадр (интервал TRAJECTORY_CASCADE_DELAY_MS),
  // поэтому Leaflet перерисовывает SVG один раз за кадр, а не на каждый вызов.
  function addLayersInFrames(layers) {
    const started = now();
    let index = 0;

    const step = () => {
      while (index < layers.length && now() - started >= index * TRAJECTORY_CASCADE_DELAY_MS) {
        try {
          layers[index].addTo(map);
        } catch (error) {
          console.warn('Слой траектории не добавлен', error);
        }
        // Подписи забоев открываются только у слоёв, уже стоящих на карте.
        syncBottomholeLabels();
        index += 1;
      }

      if (index < layers.length) {
        nextFrame(step);
      }
    };

    nextFrame(step);
  }

  // Готовность базового слоя: первый load тайлов или fallback-таймаут. Промис только
  // резолвится — ошибки тайлов не должны ломать вводную анимацию.
  function whenTilesReady(layer, timeoutMs) {
    return new Promise((resolve) => {
      let settled = false;
      const done = () => {
        if (settled) {
          return;
        }
        settled = true;
        resolve();
      };

      if (layer && typeof layer.once === 'function') {
        layer.once('load', done);
      }
      setTimeout(done, timeoutMs);
    });
  }

  // Пользователь просил меньше движения — перелёт пропускаем целиком.
  function prefersReducedMotion() {
    if (typeof window.matchMedia !== 'function') {
      return false;
    }
    try {
      return window.matchMedia('(prefers-reduced-motion: reduce)').matches;
    } catch (error) {
      return false;
    }
  }

  // Вводная анимация. Гарантии: полёт стартует только после готовности тайлов,
  // любое исключение в цепочке сразу показывает финальный вид, а не вид мира.
  function startIntro(tilesReady, located, list) {
    const fallbackToFinal = (message, error) => {
      if (message) {
        console.warn(message, error);
      }
      try {
        applyFinalView(located);
      } catch (viewError) {
        console.warn('Финальный вид карты не применён', viewError);
      }
      revealMapData();
      drawTrajectoriesCascade(list);
      requestAutoSelect(located);
    };

    try {
      tilesReady.then(() => {
        try {
          flyToCluster(located);

          // onArrived может прийти дважды (moveend и страховочный таймер) — обрабатываем один раз.
          let arrived = false;
          const onArrived = () => {
            if (arrived) {
              return;
            }
            arrived = true;
            // Гарантия: если перелёт по любой причине не доехал до финального зума
            // (прерван, троттлинг кадров, сбой анимации), сразу ставим финальный вид.
            // Когда валидных устьев нет, нейтральный вид уже выставлен — не дублируем.
            try {
              if (located.length > 0 && Math.abs(map.getZoom() - INTRO_TARGET_ZOOM) > 0.01) {
                applyFinalView(located);
              }
            } catch (error) {
              console.warn('Финальный вид не применён', error);
            }
            // Прибыли: только теперь проявляем данные (fade-in ~400 мс из style.css),
            // а затем автоматически выбираем самую добывающую скважину.
            revealMapData();
            drawTrajectoriesCascade(list);
            requestAutoSelect(located);
          };

          map.once('moveend', onArrived);
          setTimeout(onArrived, INTRO_DURATION_MS + INTRO_SAFETY_MS);
        } catch (error) {
          fallbackToFinal('Вводный перелёт не выполнен', error);
        }
      }).catch((error) => {
        fallbackToFinal('Вводная анимация пропущена', error);
      });
    } catch (error) {
      fallbackToFinal('Вводная анимация не запущена', error);
    }
  }

  // Пока на контейнере карты висит класс data-pending, панели слоёв прозрачны
  // (см. style.css): с высоты космоса видна только карта, а не пятно из слитых
  // маркеров. Класс ставится до добавления слоёв.
  function hideMapData() {
    dataPending = true;
    const container = el('map');
    if (container !== null && container.classList) {
      container.classList.add(MAP_DATA_PENDING_CLASS);
    }
  }

  // Снятие класса запускает CSS-переход opacity 400 мс — плавное проявление данных.
  // Вызывается после прилёта, а при prefers-reduced-motion — сразу после финального вида.
  function revealMapData() {
    if (!dataPending) {
      return;
    }

    dataPending = false;
    const container = el('map');
    if (container !== null && container.classList) {
      container.classList.remove(MAP_DATA_PENDING_CLASS);
    }

    // Подписи забоев открываем только у слоёв, которые уже на карте.
    syncBottomholeLabels();
  }

  // Слой подписей мест: добавляется на карту только на зуме ≥ LABEL_MIN_ZOOM.
  function createLabelLayer(target) {
    let added = false;

    const layer = L.tileLayer(LABEL_TILE_URL, {
      pane: LABEL_PANE,
      maxZoom: TILE_MAX_ZOOM,
      opacity: LABEL_TILE_OPACITY
    });

    const sync = () => {
      const need = target.getZoom() >= LABEL_MIN_ZOOM;
      if (need === added) {
        return;
      }
      if (need) {
        layer.addTo(target);
      } else {
        target.removeLayer(layer);
      }
      added = need;
    };

    target.on('zoomend', sync);
    sync();

    return layer;
  }

  // ------------------------------------------------------------------
  // Слои SODIR: лицензии и контуры месторождений (GeoJSON из /api/sodir/*)
  // ------------------------------------------------------------------

  // ------------------------------------------------------------------
  // Выбор объекта SODIR (поле / ствол) и карточка
  // ------------------------------------------------------------------

  // Базовый стиль полигона SODIR по типу объекта. У стволов стиля нет: точки
  // рисует Canvas-рендерер, и подсветка полигонов их не касается.
  function sodirPolygonStyle(type) {
    if (type === 'licence') {
      return SODIR_LICENCE_STYLE;
    }
    if (type === 'field') {
      return SODIR_FIELD_STYLE;
    }
    return null;
  }

  // Подсветка выбранного полигона (лицензия/месторождение) и возврат к базовому
  // стилю при снятии выбора.
  function styleSodirPolygon(layer, type, selected) {
    const base = sodirPolygonStyle(type);
    if (base === null || layer === null || typeof layer.setStyle !== 'function') {
      return;
    }
    if (!selected) {
      layer.setStyle(base);
      return;
    }
    layer.setStyle({
      color: SELECTION_COLOR,
      weight: base.weight + SODIR_SELECTED_WEIGHT_BONUS,
      opacity: 1,
      fillColor: SELECTION_COLOR,
      fillOpacity: SODIR_SELECTED_FILL_OPACITY
    });
    if (typeof layer.bringToFront === 'function') {
      layer.bringToFront();
    }
  }

  function clearSodirHighlight() {
    if (selectedSodir !== null) {
      styleSodirPolygon(selectedSodir.layer, selectedSodir.type, false);
    }
  }

  function selectSodirObject(type, properties, layer, options) {
    if (selectedWell !== null) {
      // Убираем подсветку скважины Volve, но панель не закрываем — на её месте
      // показываем карточку выбранного объекта SODIR.
      highlightWell(selectedWell.wellId, false);
      selectedWell = null;
      selectedMonthly = null;
      selectionToken += 1;
    }

    // Подсветка предыдущего полигона SODIR снимается до присвоения нового выбора.
    clearSodirHighlight();

    selectedSodir = { type, properties: properties || {}, layer: layer || null };
    styleSodirPolygon(selectedSodir.layer, selectedSodir.type, true);
    syncWellListSelection();
    showSodirCard(type, selectedSodir.properties, options);
    persistSelection();
  }

  // ------------------------------------------------------------------
  // Сохранение состояния (карта, слои, выбор) в sessionStorage
  // ------------------------------------------------------------------

  function saveMapState() {
    if (!map) {
      return;
    }
    try {
      const center = map.getCenter();
      sessionStorage.setItem(MAP_STATE_SESSION_KEY, JSON.stringify({
        center: [center.lat, center.lng],
        zoom: map.getZoom()
      }));
    } catch (error) {
      // sessionStorage недоступен (приватный режим) — просто пропускаем.
    }
  }

  function readMapState() {
    try {
      const raw = sessionStorage.getItem(MAP_STATE_SESSION_KEY);
      if (!raw) {
        return null;
      }
      const parsed = JSON.parse(raw);
      if (!parsed || !Array.isArray(parsed.center) || parsed.center.length < 2) {
        return null;
      }
      const lat = Number(parsed.center[0]);
      const lng = Number(parsed.center[1]);
      const zoom = Number(parsed.zoom);
      if (!Number.isFinite(lat) || !Number.isFinite(lng) || !Number.isFinite(zoom)) {
        return null;
      }
      if (Math.abs(lat) > 90 || Math.abs(lng) > 180) {
        return null;
      }
      return { center: [lat, lng], zoom };
    } catch (error) {
      return null;
    }
  }

  function saveLayerState() {
    try {
      const state = {};
      for (const kind of Object.keys(sodirLayers)) {
        const toggle = sodirLayers[kind].toggle;
        if (toggle !== null && toggle !== undefined) {
          state[kind] = Boolean(toggle.checked);
        }
      }
      sessionStorage.setItem(LAYER_STATE_SESSION_KEY, JSON.stringify(state));
    } catch (error) {
      // ignore
    }
  }

  function applySavedLayerState() {
    let state = null;
    try {
      const raw = sessionStorage.getItem(LAYER_STATE_SESSION_KEY);
      state = raw ? JSON.parse(raw) : null;
    } catch (error) {
      state = null;
    }
    if (!state || typeof state !== 'object') {
      return;
    }
    for (const kind of Object.keys(sodirLayers)) {
      const toggle = sodirLayers[kind].toggle;
      if (toggle !== null && typeof state[kind] === 'boolean') {
        toggle.checked = state[kind];
      }
    }
  }

  function persistSelection() {
    try {
      if (selectedWell !== null) {
        sessionStorage.setItem(SELECTION_SESSION_KEY, JSON.stringify({
          type: 'well',
          wellId: selectedWell.wellId
        }));
      } else if (selectedSodir !== null) {
        sessionStorage.setItem(SELECTION_SESSION_KEY, JSON.stringify({
          type: selectedSodir.type,
          properties: selectedSodir.properties
        }));
      } else {
        sessionStorage.removeItem(SELECTION_SESSION_KEY);
      }
    } catch (error) {
      // ignore
    }
  }

  function readSelection() {
    try {
      const raw = sessionStorage.getItem(SELECTION_SESSION_KEY);
      if (!raw) {
        return null;
      }
      const parsed = JSON.parse(raw);
      return parsed && typeof parsed === 'object' ? parsed : null;
    } catch (error) {
      return null;
    }
  }

  // Восстанавливает выбранный объект, как только нужные данные загружены.
  function tryResolvePendingSelection() {
    if (pendingSelection === null || selectionRestored) {
      return;
    }
    const type = pendingSelection.type;
    if (type === 'well') {
      if (!wellsDataReady) {
        return;
      }
      const well = wellsById.get(Number(pendingSelection.wellId));
      pendingSelection = null;
      selectionRestored = true;
      if (well !== undefined) {
        // После F5/Ctrl+F5 выбранная скважина восстанавливается (подсветка,
        // график, сводка), но активной остаётся вкладка «AI-ассистент».
        selectWell(well, { switchTab: false });
      }
      return;
    }
    if (type === 'licence' || type === 'field' || type === 'wellbore') {
      if (!sodirDataReady) {
        return;
      }
      const properties = pendingSelection.properties || {};
      let layer = null;
      if (type === 'field') {
        const entry = fieldIndex.find((item) => item.name === properties.fieldName);
        if (entry !== undefined) {
          layer = entry.layer;
        }
      } else if (type === 'licence') {
        const entry = licenceIndex.find((item) => item.name === properties.name);
        if (entry !== undefined) {
          layer = entry.layer;
        }
      }
      pendingSelection = null;
      selectionRestored = true;
      selectSodirObject(type, properties, layer, { switchTab: false });
      return;
    }
    pendingSelection = null;
  }

  function popupRow(label, value) {
    if (value === null || value === undefined || value === '') {
      return '';
    }
    return `<div class="sodir-popup-row"><dt>${escapeHtml(label)}</dt><dd>${escapeHtml(value)}</dd></div>`;
  }

  // Кнопка попапа любого объекта (лицензия, месторождение, ствол SODIR,
  // скважина Volve): переключает сайдбар на AI-ассистента и задаёт вопрос
  // об объекте. Тип, имя и (опционально) месторождение уходят в data-атрибуты
  // (экранировано escapeHtml), клик ловится делегированным обработчиком
  // initSodirPopupAskAi.
  function popupAskAiButton(type, name, field) {
    const label = typeof name === 'string' ? name.trim() : '';
    if (label.length === 0) {
      return '';
    }
    const fieldName = typeof field === 'string' ? field.trim() : '';
    const fieldAttr = fieldName.length > 0
      ? ` data-ask-field="${escapeHtml(fieldName)}"`
      : '';
    return `<div class="sodir-popup-actions">` +
      `<button type="button" class="popup-ask-ai-btn" data-ask-type="${escapeHtml(type)}" ` +
      `data-ask-name="${escapeHtml(label)}"${fieldAttr} ` +
      `aria-label="Спросить у AI-ассистента: ${escapeHtml(label)}">Спросить у AI-ассистента</button></div>`;
  }

  function licencePopupHtml(properties) {
    const props = properties || {};
    const rows =
      popupRow('Статус', props.status) +
      popupRow('Район', props.mainArea) +
      popupRow('Фаза', props.phaseCurrent);
    return `<div class="sodir-popup"><div class="sodir-popup-title">Лицензия ${escapeHtml(props.name || '')}</div>` +
      `<dl class="sodir-popup-list">${rows}</dl>` +
      popupAskAiButton('licence', props.name) +
      `</div>`;
  }

  function fieldPopupHtml(properties) {
    const props = properties || {};
    const rows =
      popupRow('Статус', props.currentActivityStatus) +
      popupRow('Район', props.mainArea) +
      popupRow('Углеводороды', props.hcType);
    return `<div class="sodir-popup"><div class="sodir-popup-title">Месторождение ${escapeHtml(props.fieldName || '')}</div>` +
      `<dl class="sodir-popup-list">${rows}</dl>` +
      popupAskAiButton('field', props.fieldName) +
      `</div>`;
  }

  function syncSodirLayer(kind) {
    const state = sodirLayers[kind];
    if (state.layer === null || state.toggle === null) {
      return;
    }
    if (state.toggle.checked) {
      state.layer.addTo(map);
      return;
    }
    map.removeLayer(state.layer);
    // Canvas-рендерер Leaflet держит на карте отдельным слоем: без явного снятия
    // его <canvas> остаётся в DOM и после выключения чекбокса (нужен Ctrl+F5).
    if (state.renderer) {
      map.removeLayer(state.renderer);
    }
  }

  // Цвет точки ствола SODIR по существующему свойству purpose (бэкенд отдаёт
  // wlbPurpose: PRODUCTION/INJECTION — добывающие, WILDCAT/APPRAISAL/OBSERVATION —
  // поисково-разведочные, остальное — прочие).
  function wellboreColor(purpose) {
    const key = String(purpose || '').trim().toUpperCase();
    if (SODIR_WELLBORE_DEVELOPMENT_PURPOSES.has(key)) {
      return SODIR_WELLBORE_COLOR_DEVELOPMENT;
    }
    if (SODIR_WELLBORE_EXPLORATION_PURPOSES.has(key)) {
      return SODIR_WELLBORE_COLOR_EXPLORATION;
    }
    return SODIR_WELLBORE_COLOR_OTHER;
  }

  // Назначение ствола SODIR (wlbPurpose) — по-русски, с исходным кодом.
  function sodirPurposeLabel(purpose) {
    const raw = typeof purpose === 'string' ? purpose.trim() : '';
    if (raw.length === 0) {
      return '';
    }
    const labels = {
      PRODUCTION: 'добывающая',
      INJECTION: 'нагнетательная',
      WILDCAT: 'поисково-разведочная',
      APPRAISAL: 'оценочная',
      OBSERVATION: 'наблюдательная'
    };
    const translated = labels[raw.toUpperCase()];
    return translated ? `${raw} — ${translated}` : raw;
  }

  function wellborePopupHtml(properties) {
    const props = properties || {};
    const rows =
      popupRow('Месторождение', props.fieldName) +
      popupRow('Назначение', sodirPurposeLabel(props.purpose)) +
      popupRow('Код НПД', props.npdidWellbore);
    return `<div class="sodir-popup"><div class="sodir-popup-title">Ствол ${escapeHtml(props.wellboreName || '')}</div>` +
      `<dl class="sodir-popup-list">${rows}</dl>` +
      popupAskAiButton('wellbore', props.wellboreName, props.fieldName) +
      `</div>`;
  }

  // Попап скважины Volve: код НПД, месторождение, тип OP/WI и глубины.
  // Кнопка «Спросить у AI-ассистента» уходит в тот же делегированный обработчик,
  // что и попапы SODIR.
  function volveWellPopupHtml(well) {
    if (!well || typeof well !== 'object') {
      return '';
    }
    const meta = wellTypeMeta(well.type);
    const typeRow = meta === null
      ? popupRow('Тип', well.type || '—')
      : `<div class="sodir-popup-row"><dt>Тип</dt>` +
        `<dd class="sodir-popup-type">${wellTypeBadge(well)}` +
        `<span>${escapeHtml(meta.label)}</span></dd></div>`;
    const md = toFiniteNumber(well.tdMd);
    const tvd = toFiniteNumber(well.tdTvd);
    const rows = popupRow('Месторождение', well.field) +
      typeRow +
      popupRow('Код НПД', well.npdWellBoreCode) +
      (md === null ? '' : popupRow('Забой (MD)', `${formatNumber(md)} м`)) +
      (tvd === null ? '' : popupRow('Забой (TVD)', `${formatNumber(tvd)} м`));

    return `<div class="sodir-popup sodir-popup-well">` +
      `<div class="sodir-popup-title">Скважина ${escapeHtml(well.name || '')}</div>` +
      `<dl class="sodir-popup-list">${rows}</dl>` +
      popupAskAiButton('volve-well', well.name, well.field || 'VOLVE') +
      `</div>`;
  }

  // Слой стволов SODIR (~8 500 точек) рисуется через Canvas-рендерер Leaflet:
  // один canvas вместо тысяч DOM-узлов SVG — карта не «подвисает» при отрисовке.
  function buildWellboreLayer(geojson) {
    const renderer = L.canvas({ padding: 0.5, pane: SODIR_WELLBORE_PANE });
    sodirLayers.wellbores.renderer = renderer;
    wellboreIndex = [];
    return L.geoJSON(geojson, {
      pointToLayer: (feature, latlng) => {
        const purpose = feature && feature.properties ? feature.properties.purpose : null;
        const color = wellboreColor(purpose);
        const marker = L.circleMarker(latlng, {
          renderer: renderer,
          radius: SODIR_WELLBORE_RADIUS,
          color: color,
          weight: 1,
          opacity: 0.9,
          fillColor: color,
          fillOpacity: 0.85
        });
        wellboreIndex.push({ lat: latlng.lat, lng: latlng.lng, latlng, layer: marker });
        return marker;
      },
      onEachFeature: (feature, layer) => {
        layer.bindPopup(() => wellborePopupHtml(feature.properties));
        layer.on('click', () => selectSodirObject('wellbore', feature.properties, layer));
      }
    });
  }

  // Клик по кружку ствола ловим на контейнере карты в фазе захвата: canvas слоя
  // пропускает DOM-события (pointer-events: none в style.css), поэтому без своего
  // попадания ствол не выбрался бы. Фаза захвата даёт стволу приоритет над
  // полигоном поля/лицензии, который лежит в пейне ниже и получил бы клик первым.
  function initWellboreHitTest() {
    if (wellboreHitTestBound) {
      return;
    }
    const container = map.getContainer();
    if (!container || typeof container.addEventListener !== 'function') {
      return;
    }
    container.addEventListener('click', handleWellboreClick, true);
    wellboreHitTestBound = true;
  }

  // Приоритет клика повторяет порядок отрисовки: устья, траектории и забои Volve
  // лежат выше пейна стволов, а сайдбар и контролы карты — вообще не карта.
  // Таким объектам клик отдаём как есть, свой перехват не делаем.
  function isWellboreClickTarget(target) {
    if (!target || typeof target.closest !== 'function') {
      return false;
    }
    if (target.closest('.leaflet-popup-pane') !== null || target.closest('.leaflet-control') !== null) {
      return false;
    }
    if (target.closest('.leaflet-map-pane') === null && target !== map.getContainer()) {
      return false;
    }
    const pane = target.closest('.leaflet-pane');
    const sodirPolygonPane = pane !== null && (
      pane.classList.contains('leaflet-licences-pane') ||
      pane.classList.contains('leaflet-fields-pane')
    );
    const interactive = Boolean(target.classList && target.classList.contains('leaflet-interactive'));
    return !(interactive && !sodirPolygonPane);
  }

  // Ближайший к точке клика ствол в пределах радиуса кружка и допуска.
  // Отбор по широте/долготе переводит в пиксели только точки из окна ±допуск:
  // иначе все ~8 500 стволов пересчитывались бы на каждый клик.
  function findWellboreAt(containerPoint) {
    const limit = SODIR_WELLBORE_RADIUS + SODIR_WELLBORE_CLICK_TOLERANCE;
    const cornerA = map.containerPointToLatLng(L.point(containerPoint.x - limit, containerPoint.y - limit));
    const cornerB = map.containerPointToLatLng(L.point(containerPoint.x + limit, containerPoint.y + limit));
    const latMin = Math.min(cornerA.lat, cornerB.lat);
    const latMax = Math.max(cornerA.lat, cornerB.lat);
    const lngMin = Math.min(cornerA.lng, cornerB.lng);
    const lngMax = Math.max(cornerA.lng, cornerB.lng);

    let found = null;
    let best = limit * limit;
    for (const entry of wellboreIndex) {
      if (entry.lat < latMin || entry.lat > latMax || entry.lng < lngMin || entry.lng > lngMax) {
        continue;
      }
      const screen = map.latLngToContainerPoint(entry.latlng);
      const dx = screen.x - containerPoint.x;
      const dy = screen.y - containerPoint.y;
      const distance = dx * dx + dy * dy;
      if (distance <= best) {
        best = distance;
        found = entry;
      }
    }
    return found;
  }

  function handleWellboreClick(event) {
    const state = sodirLayers.wellbores;
    if (state.layer === null || !map.hasLayer(state.layer)) {
      return;
    }
    if (!isWellboreClickTarget(event.target)) {
      return;
    }
    const hit = findWellboreAt(map.mouseEventToContainerPoint(event));
    if (hit === null) {
      return;
    }
    // Клик наш: гасим его, иначе полигон под кружком откроет свою карточку.
    if (typeof event.stopPropagation === 'function') {
      event.stopPropagation();
    }
    // Событие ствола собираем в том же виде, что и Canvas-рендерер Leaflet:
    // по latlng открывается попап (bindPopup), по клику — карточка в панели.
    const containerPoint = map.latLngToContainerPoint(hit.latlng);
    hit.layer.fire('click', {
      originalEvent: event,
      containerPoint,
      layerPoint: map.containerPointToLayerPoint(containerPoint),
      latlng: hit.latlng
    }, true);
  }

  function buildSodirLayer(geojson, pane, style, popupBuilder, onFeature) {
    return L.geoJSON(geojson, {
      pane: pane,
      style: style,
      onEachFeature: (feature, layer) => {
        layer.bindPopup(() => popupBuilder(feature.properties));
        if (typeof onFeature === 'function') {
          onFeature(feature, layer);
        }
      }
    });
  }

  // Загружает слои SODIR (лицензии, месторождения, стволы) и вешает чекбоксы.
  // Ошибки отдельных слоёв не валят карту скважин.
  async function loadSodirLayers() {
    sodirLayers.licences.toggle = el('toggle-licences');
    sodirLayers.fields.toggle = el('toggle-fields');
    sodirLayers.wellbores.toggle = el('toggle-wellbores');

    // Восстанавливаем состояния чекбоксов до построения слоёв.
    applySavedLayerState();

    const bindToggle = (kind) => {
      const state = sodirLayers[kind];
      if (state.toggle !== null) {
        state.toggle.addEventListener('change', () => {
          syncSodirLayer(kind);
          saveLayerState();
        });
      }
    };
    bindToggle('licences');
    bindToggle('fields');
    bindToggle('wellbores');

    try {
      const [licences, fields, wellbores] = await Promise.all([
        fetchJson('/api/sodir/licences').catch((error) => {
          console.warn('Слой лицензий SODIR не загружен', error);
          return null;
        }),
        fetchJson('/api/sodir/fields').catch((error) => {
          console.warn('Слой месторождений SODIR не загружен', error);
          return null;
        }),
        fetchJson('/api/sodir/wellbores').catch((error) => {
          console.warn('Слой скважин SODIR не загружен', error);
          return null;
        })
      ]);

      if (licences !== null) {
        licenceIndex = [];
        sodirLayers.licences.layer = buildSodirLayer(
          licences, LICENCE_PANE, SODIR_LICENCE_STYLE, licencePopupHtml,
          (feature, layer) => {
            const name = feature && feature.properties ? feature.properties.name : null;
            if (typeof name === 'string' && name.length > 0) {
              licenceIndex.push({ name, layer, properties: feature.properties });
            }
            layer.on('click', () => selectSodirObject('licence', feature.properties, layer));
          });
        syncSodirLayer('licences');
      }

      if (fields !== null) {
        fieldIndex = [];
        sodirLayers.fields.layer = buildSodirLayer(
          fields, FIELD_PANE, SODIR_FIELD_STYLE, fieldPopupHtml,
          (feature, layer) => {
            const name = feature && feature.properties ? feature.properties.fieldName : null;
            if (typeof name === 'string' && name.length > 0) {
              fieldIndex.push({ name, layer, properties: feature.properties });
            }
            layer.on('click', () => selectSodirObject('field', feature.properties, layer));
          });
        syncSodirLayer('fields');
      }

      if (wellbores !== null) {
        sodirLayers.wellbores.layer = buildWellboreLayer(wellbores);
        initWellboreHitTest();
        syncSodirLayer('wellbores');
      }
    } catch (error) {
      console.warn('Слои SODIR не загружены', error);
    } finally {
      sodirDataReady = true;
      refreshFieldDrawer();
      tryResolvePendingSelection();
    }
  }

  // ------------------------------------------------------------------
  // Левый сайдбар месторождений (сворачиваемая панель вместо поиска)
  // ------------------------------------------------------------------

  function refreshFieldDrawer() {
    const sorted = fieldIndex
      .slice()
      .sort((a, b) => a.name.localeCompare(b.name, 'ru', { sensitivity: 'base' }));
    drawerEntries = [{ key: 'volve', name: 'Volve', type: 'volve' }].concat(
      sorted.map((item) => ({
        key: 'field:' + item.name,
        name: item.name,
        type: 'field',
        entry: item
      })));

    const filter = el('field-drawer-filter');
    renderFieldDrawer(filter !== null ? filter.value : '');
  }

  function renderFieldDrawer(query) {
    const list = el('field-drawer-list');
    if (list === null) {
      return;
    }
    const needle = String(query || '').trim().toLowerCase();
    const entries = drawerEntries.filter((item) =>
      needle.length === 0 || item.name.toLowerCase().includes(needle));

    if (entries.length === 0) {
      list.innerHTML = '<li class="field-drawer-empty">Ничего не найдено</li>';
      return;
    }

    list.innerHTML = entries.map((item) =>
      `<li><button type="button" class="field-drawer-item` +
      `${item.type === 'volve' ? ' field-drawer-item--volve' : ''}" ` +
      `data-field-key="${escapeHtml(item.key)}">${escapeHtml(item.name)}</button></li>`).join('');
  }

  function setFieldDrawerOpen(open) {
    const drawer = el('field-drawer');
    const toggle = el('field-drawer-toggle');
    if (drawer === null) {
      return;
    }
    drawer.classList.toggle('open', open);
    drawer.setAttribute('aria-hidden', open ? 'false' : 'true');
    if (toggle !== null) {
      toggle.setAttribute('aria-expanded', open ? 'true' : 'false');
    }
    if (open) {
      const filter = el('field-drawer-filter');
      if (filter !== null && typeof filter.focus === 'function') {
        filter.focus();
      }
    }
  }

  function closeFieldDrawer() {
    setFieldDrawerOpen(false);
  }

  function toggleFieldDrawer() {
    const drawer = el('field-drawer');
    if (drawer === null) {
      return;
    }
    setFieldDrawerOpen(!drawer.classList.contains('open'));
  }

  function selectFieldEntry(entry) {
    if (entry === undefined || entry === null) {
      return;
    }
    if (entry.layer && typeof entry.layer.getBounds === 'function') {
      try {
        map.flyToBounds(entry.layer.getBounds(), {
          padding: [FIELD_FLY_PADDING, FIELD_FLY_PADDING],
          maxZoom: FIELD_FLY_MAX_ZOOM
        });
      } catch (error) {
        console.warn('Перелёт к месторождению SODIR не выполнен', error);
      }
      if (typeof entry.layer.openPopup === 'function') {
        entry.layer.openPopup();
      }
    }
    selectSodirObject('field', entry.properties, entry.layer);
  }

  function selectVolve() {
    const bounds = computeCluster(volveWells);
    if (bounds.isValid()) {
      try {
        map.flyToBounds(bounds, {
          padding: [FIELD_FLY_PADDING, FIELD_FLY_PADDING],
          maxZoom: VOLVE_FLY_MAX_ZOOM
        });
      } catch (error) {
        console.warn('Перелёт к месторождению Volve не выполнен', error);
      }
    }
    activateTab('card');
    openPanel();
    const best = pickTopProducingWell(volveWells);
    if (best !== null) {
      selectWell(best);
    }
  }

  function selectFieldByKey(key) {
    const entry = drawerEntries.find((item) => item.key === key);
    if (entry === undefined) {
      return;
    }
    closeFieldDrawer();
    if (entry.type === 'volve') {
      selectVolve();
      return;
    }
    selectFieldEntry(entry.entry);
  }

  function initFieldDrawer() {
    const drawer = el('field-drawer');
    const toggle = el('field-drawer-toggle');
    const filter = el('field-drawer-filter');
    const list = el('field-drawer-list');
    const close = el('field-drawer-close');

    // Панель и кнопка лежат поверх карты — не даём кликам/скроллу уходить в Leaflet.
    if (L.DomEvent && typeof L.DomEvent.disableClickPropagation === 'function') {
      if (drawer !== null) {
        L.DomEvent.disableClickPropagation(drawer);
        L.DomEvent.disableScrollPropagation(drawer);
      }
      if (toggle !== null) {
        L.DomEvent.disableClickPropagation(toggle);
      }
    }

    if (toggle !== null) {
      toggle.addEventListener('click', toggleFieldDrawer);
    }
    if (close !== null) {
      close.addEventListener('click', closeFieldDrawer);
    }
    if (filter !== null) {
      filter.addEventListener('input', () => renderFieldDrawer(filter.value));
    }
    if (list !== null) {
      list.addEventListener('click', (event) => {
        const target = event.target;
        const button = target && typeof target.closest === 'function'
          ? target.closest('[data-field-key]')
          : null;
        if (button === null) {
          return;
        }
        selectFieldByKey(button.getAttribute('data-field-key'));
      });
    }

    refreshFieldDrawer();
  }

  // ------------------------------------------------------------------
  // AI-ассистент (RAG-чат по описаниям месторождений)
  // ------------------------------------------------------------------

  function scrollChatToBottom() {
    const messages = el('chat-messages');
    if (messages !== null) {
      messages.scrollTop = messages.scrollHeight;
    }
  }

  function appendChatMessage(role, text) {
    const container = el('chat-messages');
    if (container === null) {
      return null;
    }
    const wrapper = document.createElement('div');
    wrapper.className = `chat-msg chat-msg-${role}`;
    const bubble = document.createElement('div');
    bubble.className = 'chat-bubble';
    // textContent исключает внедрение HTML из ответа модели или вопроса.
    bubble.textContent = text;
    wrapper.appendChild(bubble);
    container.appendChild(wrapper);
    scrollChatToBottom();
    return { wrapper, bubble };
  }

  function formatSource(source) {
    if (!source || typeof source !== 'object') {
      return '';
    }
    const label = [source.fieldName || source.wellName, source.heading]
      .filter((part) => typeof part === 'string' && part.length > 0)
      .join(' / ');
    if (label.length === 0) {
      return 'Источник';
    }
    return label;
  }

  // Тип источника → бейдж. Сервер отдаёт sourceType (пока это field_description
  // из Qdrant), а [БД GeoPulse] и [1С] приходят inline-цитатами в тексте ответа.
  function sourceTypeBadge(source) {
    const raw = String(source && source.sourceType ? source.sourceType : '').trim().toLowerCase();
    if (raw.includes('1c') || raw.includes('1с')) {
      return {
        cls: 'is-1c',
        label: '1С'
      };
    }
    if (raw.includes('db') || raw.includes('geopulse') || raw.includes('sql') || raw.includes('database')) {
      return {
        cls: 'is-db',
        label: 'БД GeoPulse'
      };
    }
    return {
      cls: 'is-doc',
      label: 'Field / Heading'
    };
  }

  function appendSources(wrapper, sources) {
    if (!Array.isArray(sources) || sources.length === 0) {
      return;
    }
    const block = document.createElement('div');
    block.className = 'chat-source-block';
    const title = document.createElement('div');
    title.className = 'chat-sources-title';
    title.textContent = 'Источники';
    block.appendChild(title);

    const list = document.createElement('ul');
    list.className = 'chat-sources';
    for (const source of sources) {
      const text = formatSource(source);
      if (!text) {
        continue;
      }
      const meta = sourceTypeBadge(source);
      const item = document.createElement('li');
      item.className = 'chat-source';
      const score = typeof source.score === 'number' ? source.score.toFixed(2) : '';

      const badge = document.createElement('span');
      badge.className = `source-badge ${meta.cls}`;
      badge.textContent = meta.label;
      const label = document.createElement('span');
      label.className = 'chat-source-text';
      label.textContent = text;
      item.appendChild(badge);
      item.appendChild(label);
      if (score) {
        const scoreNode = document.createElement('span');
        scoreNode.className = 'chat-source-score';
        scoreNode.textContent = score;
        item.appendChild(scoreNode);
      }
      list.appendChild(item);
    }
    if (list.childElementCount > 0) {
      block.appendChild(list);
      wrapper.appendChild(block);
      scrollChatToBottom();
    }
  }

  // Inline-цитаты в ответе модели: [Field/Heading], [БД GeoPulse], [1С].
  // Текст ответа экранируется, в разметку попадают только наши span-бейджи —
  // HTML из ответа LLM не интерпретируется.
  const CHAT_CITATION_RE = /\[(БД GeoPulse|1[СC])\]|\[([^\[\]\n]{1,160})\/([^\[\]\n]{1,160})\]/g;

  function answerHtml(text) {
    const source = typeof text === 'string' ? text : '';
    let html = '';
    let lastIndex = 0;
    CHAT_CITATION_RE.lastIndex = 0;
    let match;
    while ((match = CHAT_CITATION_RE.exec(source)) !== null) {
      html += escapeHtml(source.slice(lastIndex, match.index));
      if (match[1]) {
        const isOneC = /1[СC]/.test(match[1]);
        const label = isOneC ? '1С' : match[1];
        const cls = isOneC ? 'cite-1c' : 'cite-db';
        html += `<span class="cite-badge ${cls}">` +
          `${escapeHtml(label)}</span>`;
      } else {
        const field = match[2].trim();
        const heading = match[3].trim();
        // Приветствие и подсказки перечисляют сам формат «[Field/Heading]» —
        // не дублируем бейдж-префикс, а показываем один аккуратный чип.
        if (field.toLowerCase() === 'field' && heading.toLowerCase() === 'heading') {
          html += `<span class="cite-badge cite-doc cite-format">` +
            `Field / Heading</span>`;
        } else {
          html += `<span class="cite-badge cite-doc">` +
            `<span class="cite-doc-mark">Field / Heading</span>` +
            `${escapeHtml(field)} / ${escapeHtml(heading)}</span>`;
        }
      }
      lastIndex = match.index + match[0].length;
    }
    html += escapeHtml(source.slice(lastIndex));
    return html;
  }

  // ------------------------------------------------------------------
  // Структурированные UI-действия ответа AI (скачать отчёт, показать на карте,
  // открыть прогноз). Приходят в response.actions; дополнительно поддерживаются
  // action-маркеры в тексте ответа для обратной совместимости.
  // ------------------------------------------------------------------

  const CHAT_ACTION_TYPES = new Set(['download', 'map', 'forecast']);
  const CHAT_ACTION_MARKER = /\[\[action:(download|map|forecast)\|([^|\]]+)(?:\|([^\]]+))?\]\]/gi;
  const CHAT_REPORT_URL = /\/api\/Reports\/(?:monthly\.xlsx|monthly\.csv|wells\/\d+\.xlsx)/gi;

  function compactActions(actions) {
    if (!Array.isArray(actions)) {
      return null;
    }
    const compact = [];
    for (const action of actions) {
      if (!action || typeof action !== 'object') {
        continue;
      }
      const type = typeof action.type === 'string' ? action.type : '';
      const label = typeof action.label === 'string' ? action.label.trim() : '';
      if (!CHAT_ACTION_TYPES.has(type) || label.length === 0) {
        continue;
      }
      const url = typeof action.url === 'string' ? action.url.trim() : '';
      const target = typeof action.target === 'string' ? action.target.trim() : '';
      if (type === 'download') {
        if (!url.startsWith('/api/Reports/')) {
          continue;
        }
        compact.push({ type, label, url });
      } else {
        if (target.length === 0) {
          continue;
        }
        compact.push({ type, label, target });
      }
    }
    return compact.length > 0 ? compact : null;
  }

  function mergeActions(first, second) {
    const merged = [];
    const seen = new Set();
    for (const list of [first, second]) {
      if (!Array.isArray(list)) {
        continue;
      }
      for (const action of list) {
        if (!action || typeof action !== 'object') {
          continue;
        }
        const key = `${action.type}|${action.url || action.target || ''}|${action.label || ''}`;
        if (seen.has(key)) {
          continue;
        }
        seen.add(key);
        merged.push(action);
      }
    }
    return merged.length > 0 ? merged : null;
  }

  function defaultDownloadLabel(url) {
    return /\.csv$/i.test(url) ? 'Скачать CSV (.csv)' : 'Скачать Excel (.xlsx)';
  }

  function extractActionsFromText(text) {
    const source = typeof text === 'string' ? text : '';
    if (source.length === 0) {
      return { text: '', actions: null };
    }
    const actions = [];
    const seen = new Set();
    const add = (action) => {
      if (!action) {
        return;
      }
      const key = `${action.type}|${action.url || action.target || ''}|${action.label}`;
      if (!seen.has(key)) {
        seen.add(key);
        actions.push(action);
      }
    };

    CHAT_ACTION_MARKER.lastIndex = 0;
    let match;
    while ((match = CHAT_ACTION_MARKER.exec(source)) !== null) {
      const type = match[1].toLowerCase();
      const value = match[2].trim();
      const label = (match[3] || '').trim();
      if (type === 'download') {
        if (value.startsWith('/api/Reports/')) {
          add({ type, label: label || defaultDownloadLabel(value), url: value });
        }
      } else if (value.length > 0) {
        const fallback = type === 'map' ? 'Показать на карте' : 'Открыть прогноз';
        add({ type, label: label || fallback, target: value });
      }
    }

    const cleaned = source.replace(CHAT_ACTION_MARKER, '').replace(/\n{3,}/g, '\n\n').trim();
    CHAT_REPORT_URL.lastIndex = 0;
    while ((match = CHAT_REPORT_URL.exec(cleaned)) !== null) {
      const url = match[0];
      add({ type: 'download', label: defaultDownloadLabel(url), url });
    }

    const compact = compactActions(actions);
    return { text: cleaned, actions: compact };
  }

  function openForecastAction(target) {
    const value = String(target || '').trim();
    if (/^\d+$/.test(value)) {
      window.location.href = `/forecast.html?wellId=${encodeURIComponent(value)}`;
      return;
    }
    window.location.href = '/forecast.html';
  }

  function focusMapAction(target) {
    const value = String(target || '').trim();
    if (value.length === 0) {
      return;
    }
    const needle = value.toLowerCase();
    const fieldEntry = drawerEntries.find((item) =>
      item.key.toLowerCase() === needle ||
      (item.name && item.name.toLowerCase() === needle));
    if (fieldEntry !== undefined) {
      activateTab('card');
      openPanel();
      selectFieldByKey(fieldEntry.key);
      return;
    }
    const well = volveWells.find((item) =>
      String(item.name || '').toLowerCase() === needle ||
      String(item.npdWellBoreCode) === value ||
      String(item.wellId) === value);
    if (well !== undefined) {
      activateTab('card');
      openPanel();
      selectWell(well);
      return;
    }
    // Объект не найден в уже загруженном каталоге — открываем сайдбар с фильтром.
    const filter = el('field-drawer-filter');
    if (filter !== null) {
      filter.value = value;
      renderFieldDrawer(value);
    }
    setFieldDrawerOpen(true);
  }

  function appendActions(wrapper, actions) {
    if (!Array.isArray(actions) || actions.length === 0) {
      return;
    }
    const list = document.createElement('div');
    list.className = 'chat-actions';
    for (const action of actions) {
      let control;
      if (action.type === 'download') {
        control = document.createElement('a');
        control.href = action.url;
        control.setAttribute('download', '');
      } else {
        control = document.createElement('button');
        control.type = 'button';
        control.addEventListener('click', () => {
          if (action.type === 'map') {
            focusMapAction(action.target);
          } else if (action.type === 'forecast') {
            openForecastAction(action.target);
          }
        });
      }
      control.className = `chat-action chat-action-${action.type}`;
      control.setAttribute('data-action-type', action.type);
      control.textContent = action.label;
      list.appendChild(control);
    }
    wrapper.appendChild(list);
    scrollChatToBottom();
  }

  function loadChatHistory() {
    try {
      const raw = sessionStorage.getItem(CHAT_SESSION_KEY);
      if (!raw) {
        return [];
      }
      const parsed = JSON.parse(raw);
      if (!Array.isArray(parsed)) {
        return [];
      }
      return parsed
        .filter((item) => item && typeof item === 'object' && typeof item.role === 'string')
        .map((item) => ({
          role: item.role === 'user' ? 'user' : 'assistant',
          text: typeof item.text === 'string' ? item.text : '',
          sources: Array.isArray(item.sources) ? item.sources : null,
          actions: Array.isArray(item.actions) ? compactActions(item.actions) : null,
          pending: item.pending === true,
          error: item.error === true
        }));
    } catch (error) {
      return [];
    }
  }

  function persistChatHistory() {
    try {
      sessionStorage.setItem(CHAT_SESSION_KEY, JSON.stringify(chatHistory));
    } catch (error) {
      // sessionStorage недоступен (приватный режим / переполнение) — просто пропускаем.
    }
  }

  // Оставляем в истории только поля, нужные для показа источников.
  function compactSources(sources) {
    if (!Array.isArray(sources)) {
      return null;
    }
    const compact = [];
    for (const source of sources) {
      if (!source || typeof source !== 'object') {
        continue;
      }
      compact.push({
        sourceType: typeof source.sourceType === 'string' ? source.sourceType : undefined,
        fieldName: typeof source.fieldName === 'string' ? source.fieldName : undefined,
        wellName: typeof source.wellName === 'string' ? source.wellName : undefined,
        heading: typeof source.heading === 'string' ? source.heading : undefined,
        score: typeof source.score === 'number' ? source.score : undefined
      });
    }
    return compact.length > 0 ? compact : null;
  }

  // Рендер восстановленного из sessionStorage сообщения (с источниками).
  function renderStoredChatMessage(message) {
    const container = el('chat-messages');
    if (container === null) {
      return;
    }
    const wrapper = document.createElement('div');
    wrapper.className = `chat-msg chat-msg-${message.role}`;
    const bubble = document.createElement('div');
    bubble.className = 'chat-bubble';
    let actions = message.actions;
    if (message.role === 'assistant' && message.pending) {
      bubble.classList.add('chat-error');
      bubble.textContent = CHAT_PENDING_RESTORED_TEXT;
    } else {
      let text = message.text;
      if (message.role === 'assistant') {
        const parsed = extractActionsFromText(text);
        text = parsed.text;
        actions = mergeActions(actions, parsed.actions);
      }
      if (message.role === 'assistant' && !message.error) {
        bubble.innerHTML = answerHtml(text);
      } else {
        bubble.textContent = text;
      }
      if (message.error) {
        bubble.classList.add('chat-error');
      }
    }
    wrapper.appendChild(bubble);
    if (message.role === 'assistant' && Array.isArray(message.sources) && message.sources.length > 0) {
      appendSources(wrapper, message.sources);
    }
    if (message.role === 'assistant') {
      appendActions(wrapper, actions);
    }
    container.appendChild(wrapper);
  }

  // Готовит историю диалога для POST /api/documents/ask: последние 4 хода user/assistant
  // (без pending/пустых), чтобы бэкенд мог переписать follow-up вопрос в самодостаточный запрос.
  function buildAskHistory(messages) {
    if (!Array.isArray(messages)) {
      return [];
    }
    const turns = [];
    for (const message of messages) {
      if (!message || typeof message !== 'object') {
        continue;
      }
      if (message.pending === true || message.error === true) {
        continue;
      }
      if (message.role !== 'user' && message.role !== 'assistant') {
        continue;
      }
      const text = typeof message.text === 'string' ? message.text.trim() : '';
      if (text.length === 0) {
        continue;
      }
      turns.push({ role: message.role, text: text });
    }
    return turns.slice(-4);
  }

  async function askQuestion(question, options) {
    const text = String(question || '').trim();
    if (text.length === 0 || chatPending) {
      return;
    }
    const opts = options || {};
    // История предыдущих ходов (до текущего вопроса) — для переписывания follow-up запроса.
    const history = buildAskHistory(chatHistory);
    const input = el('chat-input');
    if (input !== null) {
      input.value = '';
    }

    // Вопрос и pending-ответ сразу пишем в историю и sessionStorage, чтобы при
    // переходе на другую страницу разговор не потерялся.
    chatHistory.push({ role: 'user', text: text });
    appendChatMessage('user', text);
    const assistantMessage = {
      role: 'assistant',
      text: CHAT_PENDING_TEXT,
      pending: true,
      sources: null,
      actions: null
    };
    chatHistory.push(assistantMessage);
    persistChatHistory();

    const assistant = appendChatMessage('assistant', CHAT_PENDING_TEXT);
    if (assistant === null) {
      return;
    }
    assistant.bubble.classList.add('chat-pending');

    chatPending = true;
    const sendButton = el('chat-send');
    if (sendButton !== null) {
      sendButton.disabled = true;
    }

    try {
      const payload = { question: text };
      if (typeof opts.field === 'string' && opts.field.trim().length > 0) {
        payload.field = opts.field.trim();
      }
      if (history.length > 0) {
        payload.history = history;
      }
      const response = await postJson(ASK_ENDPOINT, payload);
      assistant.bubble.classList.remove('chat-pending');
      const answer = response && typeof response.answer === 'string' && response.answer.trim().length > 0
        ? response.answer
        : 'Модель не вернула ответ.';
      const parsedAnswer = extractActionsFromText(answer);
      const sources = response ? compactSources(response.sources) : null;
      const actions = mergeActions(
        response ? compactActions(response.actions) : null,
        parsedAnswer.actions);
      assistant.bubble.innerHTML = answerHtml(parsedAnswer.text);
      appendSources(assistant.wrapper, sources);
      appendActions(assistant.wrapper, actions);

      assistantMessage.text = parsedAnswer.text;
      assistantMessage.pending = false;
      assistantMessage.sources = sources;
      assistantMessage.actions = actions;
      persistChatHistory();
    } catch (error) {
      assistant.bubble.classList.remove('chat-pending');
      assistant.bubble.classList.add('chat-error');
      const errorText = 'Не удалось получить ответ: ' + (error && error.message ? error.message : error);
      assistant.bubble.textContent = errorText;
      assistantMessage.text = errorText;
      assistantMessage.pending = false;
      assistantMessage.error = true;
      assistantMessage.actions = null;
      persistChatHistory();
    } finally {
      chatPending = false;
      if (sendButton !== null) {
        sendButton.disabled = false;
      }
      scrollChatToBottom();
    }
  }

  function renderPromptChips(prompts) {
    const container = el('chat-prompts');
    if (container === null) {
      return;
    }
    container.innerHTML = prompts
      .filter((prompt) => typeof prompt === 'string' && prompt.trim().length > 0)
      .map((prompt) => `<button type="button" class="chat-chip" data-prompt="${escapeHtml(prompt)}">${escapeHtml(prompt)}</button>`)
      .join('');
  }

  async function loadPrompts() {
    try {
      const prompts = await fetchJson(PROMPTS_URL);
      renderPromptChips(Array.isArray(prompts) ? prompts : []);
    } catch (error) {
      console.warn('Стартовые вопросы AI-ассистента не загружены', error);
    }
  }

  function initChat() {
    const form = el('chat-form');
    const input = el('chat-input');
    const prompts = el('chat-prompts');

    if (form !== null) {
      form.addEventListener('submit', (event) => {
        event.preventDefault();
        if (input !== null) {
          askQuestion(input.value);
        }
      });
    }

    if (input !== null) {
      input.addEventListener('keydown', (event) => {
        if (event.key === 'Enter' && !event.shiftKey) {
          event.preventDefault();
          askQuestion(input.value);
        }
      });
    }

    if (prompts !== null) {
      prompts.addEventListener('click', (event) => {
        const target = event.target;
        const chip = target && typeof target.closest === 'function'
          ? target.closest('.chat-chip')
          : null;
        if (chip === null) {
          return;
        }
        const prompt = chip.getAttribute('data-prompt');
        if (prompt) {
          if (input !== null) {
            input.value = prompt;
          }
          askQuestion(prompt);
        }
      });
    }

    chatHistory = loadChatHistory();
    if (chatHistory.length === 0) {
      const greeting = appendChatMessage('assistant', CHAT_GREETING);
      if (greeting !== null) {
        greeting.bubble.innerHTML = answerHtml(CHAT_GREETING);
      }
    } else {
      for (const message of chatHistory) {
        renderStoredChatMessage(message);
      }
      scrollChatToBottom();
    }
    loadPrompts();
  }

  function currentObjectPrompt() {
    if (selectedWell !== null) {
      // Скважины в базе — только Volve: в Qdrant отчёты лежат с field_name «VOLVE»,
      // поэтому фильтр передаётся ровно в этом регистре. Без него в выдачу попадают
      // документы чужих месторождений (например, BRAGE), где упомянуты скважины Volve.
      return {
        text: `Расскажи о скважине ${selectedWell.name} и разработке месторождения Volve.`,
        field: 'VOLVE'
      };
    }
    if (selectedSodir !== null) {
      const props = selectedSodir.properties || {};
      if (selectedSodir.type === 'licence') {
        // Лицензия объединяет несколько полей: точного field_name для фильтра
        // выдачи нет, поэтому спрашиваем без фильтра по месторождению.
        return {
          text: `Расскажи о лицензии ${props.name || ''} на Норвежском шельфе: какие месторождения и открытия с ней связаны.`,
          field: undefined
        };
      }
      if (selectedSodir.type === 'field') {
        return {
          text: `Расскажи о месторождении ${props.fieldName || ''} и его разработке.`,
          field: props.fieldName || undefined
        };
      }
      const fieldPart = props.fieldName ? ` на месторождении ${props.fieldName}` : '';
      return {
        text: `Расскажи о стволе ${props.wellboreName || ''}${fieldPart}.`,
        field: props.fieldName || undefined
      };
    }
    return null;
  }

  function askAiAboutObject() {
    const prompt = currentObjectPrompt();
    if (prompt === null) {
      return;
    }
    activateTab('ai');
    openPanel();
    const input = el('chat-input');
    if (input !== null) {
      input.value = prompt.text;
    }
    askQuestion(prompt.text, { field: prompt.field });
  }

  // Вопрос об объекте SODIR из попапа карты: тот же путь, что и у кнопки
  // «Спросить AI об объекте», но тип и имя приходят из data-атрибутов кнопки.
  function askAiAboutSodir(type, name, field) {
    const label = String(name || '').trim();
    if (label.length === 0) {
      return;
    }
    if (map && typeof map.closePopup === 'function') {
      map.closePopup();
    }
    const fieldName = String(field || '').trim();
    let question;
    let filter;
    if (type === 'licence') {
      // Лицензия объединяет несколько полей, точного field_name для неё нет.
      question = `Расскажи о лицензии ${label} на Норвежском шельфе: какие месторождения и открытия с ней связаны.`;
      filter = undefined;
    } else if (type === 'field') {
      question = `Расскажи о месторождении ${label} и его разработке.`;
      filter = label;
    } else if (type === 'volve-well') {
      question = `Расскажи о скважине ${label} и разработке месторождения Volve.`;
      filter = 'VOLVE';
    } else if (type === 'wellbore') {
      const fieldPart = fieldName.length > 0 ? ` на месторождении ${fieldName}` : '';
      question = `Расскажи о стволе ${label}${fieldPart}.`;
      filter = fieldName.length > 0 ? fieldName : undefined;
    } else {
      const fieldPart = fieldName.length > 0 ? ` на месторождении ${fieldName}` : '';
      question = `Расскажи об объекте ${label}${fieldPart}.`;
      filter = fieldName.length > 0 ? fieldName : undefined;
    }
    activateTab('ai');
    openPanel();
    const input = el('chat-input');
    if (input !== null) {
      input.value = question;
    }
    askQuestion(question, filter ? { field: filter } : undefined);
  }

  // Делегированный обработчик кнопок «Спросить у AI-ассистента» в попапах
  // всех объектов: Leaflet создаёт попапы динамически, поэтому ловим клик на
  // уровне документа, а тип, имя и месторождение читаем из data-атрибутов.
  function initSodirPopupAskAi() {
    if (typeof document === 'undefined' || typeof document.addEventListener !== 'function') {
      return;
    }
    // Фаза захвата: контент Leaflet-попапов останавливает всплытие click,
    // поэтому обработчик кнопки обязан сработать до всплытия к попапу.
    document.addEventListener('click', (event) => {
      const target = event && event.target;
      const button = target && typeof target.closest === 'function'
        ? target.closest('.popup-ask-ai-btn')
        : null;
      if (button === null) {
        return;
      }
      if (typeof event.preventDefault === 'function') {
        event.preventDefault();
      }
      if (typeof event.stopPropagation === 'function') {
        event.stopPropagation();
      }
      askAiAboutSodir(
        button.getAttribute('data-ask-type'),
        button.getAttribute('data-ask-name'),
        button.getAttribute('data-ask-field'));
    }, true);
  }

  function showLoadError(error) {
    el('panel-title').textContent = 'Ошибка загрузки';
    el('panel-error').textContent =
      'Не удалось загрузить скважины: ' + (error && error.message ? error.message : error);
    el('panel-error').hidden = false;
    showPanelSkeleton(false);
    setCardEmpty(false);
    setChartVisible(false);
    setAskButtonVisible(false);
    activateTab('card');
    openPanel();
  }

  async function init() {
    // Иконки Leaflet лежат рядом с vendor-файлами; без явного пути L.Icon.Default
    // ищет их относительно страницы и получает 404 (marker-icon.png и др.).
    if (L.Icon && L.Icon.Default) {
      L.Icon.Default.imagePath = '/vendor/leaflet/images/';
    }

    map = L.map('map');
    const savedMapState = readMapState();
    if (savedMapState !== null) {
      // Возврат на вкладку «Карта»: восстанавливаем сохранённый центр/зум.
      map.setView(savedMapState.center, savedMapState.zoom);
    } else {
      map.setView(INTRO_CENTER, INTRO_ZOOM);
    }
    map.on('moveend', saveMapState);
    // Данные скрыты до конца вводного полёта — ставим до добавления первого слоя.
    hideMapData();

    initSidebar();
    initFieldDrawer();
    initChat();
    initSodirPopupAskAi();
    // Панель открыта по умолчанию на любой ширине: на десктопе это правая колонка,
    // на телефоне — развёрнутый нижний лист 76dvh (состояние collapsed снимается).
    // Подгон куста под телефонный лист выполнится при первом openPanel, когда
    // данные и вид карты после вводного полёта уже готовы.
    const panel = el('panel');
    if (panel !== null) {
      panel.classList.add('open');
      panel.classList.remove('collapsed');
      panel.setAttribute('aria-hidden', 'false');
    }
    if (isMobileLayout()) {
      mobilePanelFitPending = true;
    }

    // Восстановление выбранного объекта (скважина / поле / ствол) — по мере загрузки.
    pendingSelection = readSelection();

    map.createPane(TRAJECTORY_PANE);
    const pane = map.getPane(TRAJECTORY_PANE);
    if (pane) {
      pane.style.zIndex = TRAJECTORY_PANE_Z_INDEX;
    }

    // Панель забоев ниже траекторий: при пересечении клик достаётся линии.
    map.createPane(BOTTOMHOLE_PANE);
    const bottomPane = map.getPane(BOTTOMHOLE_PANE);
    if (bottomPane) {
      bottomPane.style.zIndex = BOTTOMHOLE_PANE_Z_INDEX;
    }

    map.createPane(LABEL_PANE);
    const labelPane = map.getPane(LABEL_PANE);
    if (labelPane) {
      labelPane.style.zIndex = LABEL_PANE_Z_INDEX;
    }

    // Пейны полигонов SODIR — ниже подписей и скважин Volve.
    map.createPane(LICENCE_PANE);
    const licencePane = map.getPane(LICENCE_PANE);
    if (licencePane) {
      licencePane.style.zIndex = LICENCE_PANE_Z_INDEX;
    }

    map.createPane(FIELD_PANE);
    const fieldPane = map.getPane(FIELD_PANE);
    if (fieldPane) {
      fieldPane.style.zIndex = FIELD_PANE_Z_INDEX;
    }

    // Пейн стволов SODIR — выше полигонов, ниже подписей/траекторий Volve.
    map.createPane(SODIR_WELLBORE_PANE);
    const wellborePane = map.getPane(SODIR_WELLBORE_PANE);
    if (wellborePane) {
      wellborePane.style.zIndex = SODIR_WELLBORE_PANE_Z_INDEX;
    }

    const baseLayer = L.tileLayer(TILE_URL, {
      maxZoom: TILE_MAX_ZOOM,
      attribution: TILE_ATTRIBUTION
    }).addTo(map);

    // Слушатель ставится сразу после addTo: иначе событие load можно пропустить,
    // пока ждём /api/wells, и полёт начнётся на пустой (ещё не отрисованной) карте.
    const tilesReady = whenTilesReady(baseLayer, INTRO_TILE_WAIT_MS);
    createLabelLayer(map);

    // Слои SODIR грузятся параллельно скважинам и по умолчанию выключены.
    loadSodirLayers().catch((error) => {
      console.warn('Слои SODIR не загружены', error);
    });

    const located = [];

    let wells = [];
    let loadError = null;
    try {
      wells = await fetchJson('/api/wells');
    } catch (error) {
      loadError = error;
      console.error('Список скважин не загружен', error);
    }

    const list = Array.isArray(wells) ? wells : [];

    // Маркеры устьев добавляем сразу — они образуют «куст», к которому летит карта.
    // Подписи идут колонкой вниз от куста: устья Volve лежат в пятне ~10 м (2–4 px
    // на зуме 14), поэтому доступ к каждой скважине даёт список в панели.
    list.forEach((well, index) => {
      const marker = addWellheadMarker(well, index * WELL_LABEL_STEP_Y);
      if (marker === null) {
        return;
      }

      wellLayers.set(well.wellId, { well, marker, trajectory: null });
      wellsById.set(well.wellId, well);
      located.push(well);
    });

    // Список скважин: пункт выбирает скважину тем же механизмом, что клик по карте.
    // Только скважины с валидными координатами: без устья на карте выбирать нечего.
    orderedWells = located;
    volveWells = located;
    renderWellList();
    bindWellList();

    wellsDataReady = true;
    tryResolvePendingSelection();

    if (loadError !== null || list.length === 0) {
      // Ошибка загрузки — без анимации: сразу финальный вид и сообщение об ошибке.
      applyFinalView(located);
      revealMapData();
      showLoadError(loadError);
      return;
    }

    // Фоновая предзагрузка помесячных данных: её ждут список, сводка и автовыбор.
    // Стартует до ветвления по анимации — иначе автовыбор после прилёта мог бы
    // сработать раньше самих данных и оставить панель пустой.
    preloadPromise = preloadMonthly(located).catch((error) => {
      console.warn('Помесячные данные не загружены', error);
    });

    // Подписи и размер маркеров зависят от зума; обработчик вешаем до первого перелёта.
    map.on('zoomend', syncZoomLayers);
    syncZoomLayers();

    const skipIntro = prefersReducedMotion() ||
      Boolean(sessionStorage.getItem(INTRO_SESSION_KEY)) ||
      savedMapState !== null;

    if (skipIntro) {
      // Повторный визит, возврат на вкладку «Карта» или просьба «меньше движения»:
      // без вводного полёта; сохранённый вид уже применён выше.
      if (savedMapState === null) {
        applyFinalView(located);
      }
      map.invalidateSize();
      revealMapData();
      drawTrajectoriesCascade(list);
      requestAutoSelect(located);
    } else {
      sessionStorage.setItem(INTRO_SESSION_KEY, '1');
      startIntro(tilesReady, located, list);
    }
  }

  // ------------------------------------------------------------------
  // Мостик для ui.js: быстрый тур (и ссылка /?open=ai с других страниц) может
  // попросить открыть AI-ассистента, не трогая внутренности модуля карты.
  // ------------------------------------------------------------------
  if (typeof document !== 'undefined' && typeof document.addEventListener === 'function') {
    document.addEventListener('geopulse:open-chat', () => {
      activateTab('ai');
      openPanel();
      const input = el('chat-input');
      if (input !== null && !isMobileLayout() && typeof input.focus === 'function') {
        input.focus();
      }
    });
  }

  // Кнопка закрытия панели: без неё страница работает, поэтому отсутствие элемента
  // в разметке не должно валить скрипт до инициализации карты. На десктопе крестик
  // скрыт стилями и снимает выбор; на телефоне он сворачивает лист в полоску 56px.
  const panelClose = document.getElementById('panel-close');
  if (panelClose !== null) {
    panelClose.addEventListener('click', () => {
      if (isMobileLayout()) {
        setSheetCollapsed(true);
      } else {
        clearSelection();
      }
    });
  }

  // График в панели не пересчитывает размер сам — держим его равным контейнеру.
  window.addEventListener('resize', () => {
    if (chart) {
      chart.resize();
    }
    if (map) {
      map.invalidateSize();
    }
    syncPanelToggle();
  });

  // Возврат на вкладку «Карта» (в т.ч. из bfcache) — пересчитываем размер карты.
  window.addEventListener('pageshow', () => {
    if (map) {
      map.invalidateSize();
    }
  });
  document.addEventListener('visibilitychange', () => {
    if (!document.hidden && map) {
      map.invalidateSize();
    }
  });

  init().catch((error) => {
    console.error('Инициализация карты не завершена', error);
  });
})();
