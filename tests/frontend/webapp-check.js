'use strict';

// Проверка фронтенда web/app.js без браузера: Leaflet, DOM, fetch и sessionStorage
// заменены минимальными заглушками, повторяющими существенное поведение Leaflet
// (L.latLng бросает "Invalid LatLng object" на NaN/undefined).
// Перед app.js загружается web/common.js — он поставляет window.GeoPulse.
//
// Сценарии (аргумент командной строки):
//   mixed — валидные и битые данные вперемешку: карта жива, слои строятся по валидным,
//           каждая сломанная скважина изолирована своим guard'ом;
//   empty — валидных координат нет вовсе: карта остаётся на нейтральном виде;
//   select — выбор скважины кликом по устью, линии и забою: панель со сводкой и
//           списком, бирюзовая подсветка, повторный клик снимает выбор, у Volve
//           и SODIR-объектов есть попап с кнопкой «Спросить у AI-ассистента»;
//   autoselect — после прилёта панель открывается сама на скважине с максимальной
//           суммарной нефтью (график, сводка, бирюзовая подсветка);
//   sodir — слои SODIR: кружок ствола ловит свой клик и выигрывает у полигона
//           месторождения под ним, клик мимо кружков остаётся полигону, клики по
//           объектам Volve и по интерфейсу не перехватываются, а снятая галочка
//           «Скважины SODIR» сразу убирает слой и его canvas с карты.
//
// Запуск: node tests/frontend/webapp-check.js [mixed|empty|select|autoselect|sodir]

const fs = require('fs');
const path = require('path');
const vm = require('vm');

const scenario = process.argv[2] || process.env.SCENARIO || 'mixed';
const repoRoot = path.resolve(__dirname, '..', '..');
const commonJsPath = path.join(repoRoot, 'web', 'common.js');
const appJsPath = path.join(repoRoot, 'web', 'app.js');

const warnings = [];
const sandboxConsole = {
  warn: (...args) => warnings.push(args.map(String).join(' ')),
  error: (...args) => warnings.push('ERROR: ' + args.map(String).join(' ')),
  log: (...args) => process.stdout.write(args.map(String).join(' ') + '\n')
};

class LatLng {
  constructor(lat, lng) {
    if (!Number.isFinite(lat) || !Number.isFinite(lng)) {
      throw new Error('Invalid LatLng object: (' + lat + ', ' + lng + ')');
    }
    this.lat = lat;
    this.lng = lng;
  }
}

function latLngBounds(initial) {
  const bounds = {
    sw: null,
    ne: null,
    extend(value) {
      const ll = Array.isArray(value) ? new LatLng(Number(value[0]), Number(value[1])) : value;
      if (!ll) {
        return bounds;
      }
      if (bounds.sw === null) {
        bounds.sw = { lat: ll.lat, lng: ll.lng };
        bounds.ne = { lat: ll.lat, lng: ll.lng };
        return bounds;
      }
      bounds.sw.lat = Math.min(bounds.sw.lat, ll.lat);
      bounds.sw.lng = Math.min(bounds.sw.lng, ll.lng);
      bounds.ne.lat = Math.max(bounds.ne.lat, ll.lat);
      bounds.ne.lng = Math.max(bounds.ne.lng, ll.lng);
      return bounds;
    },
    isValid() {
      return bounds.sw !== null && bounds.ne !== null;
    },
    getCenter() {
      return [(bounds.sw.lat + bounds.ne.lat) / 2, (bounds.sw.lng + bounds.ne.lng) / 2];
    }
  };

  if (Array.isArray(initial)) {
    for (const item of initial) {
      bounds.extend(item);
    }
  }

  return bounds;
}

const mapCalls = { setView: [], flyTo: [], added: [], removed: [] };
// Слои, реально лежащие на карте: нужно для map.hasLayer и проверки снятия слоёв.
const mapLayers = new Set();
// Контейнер карты создаётся лениво: document появляется ниже по файлу.
let mapContainerNode = null;
// Линейная «проекция» стенда: контейнерные пиксели ↔ координаты. По ней
// app.js считает попадание клика по кружку ствола SODIR (canvas пропускает
// DOM-события, поэтому попадание считается по координатам).
const PIXELS_PER_DEGREE = 1000;
const PROJECTION_ORIGIN = { lat: 60, lng: 0 };
let currentZoom = 4;
const map = {
  setView(center, zoom) {
    mapCalls.setView.push({ center: new LatLng(Number(center[0]), Number(center[1])), zoom });
    currentZoom = zoom;
    return map;
  },
  flyTo(center, zoom, options) {
    mapCalls.flyTo.push({ center: new LatLng(Number(center[0]), Number(center[1])), zoom, options });
    // Полёт в заглушке долетает сразу: endZoom = targetZoom.
    currentZoom = zoom;
    return map;
  },
  once(event, cb) {
    // Имитируем завершение перелёта сразу, чтобы каскад траекторий стартовал.
    if (event === 'moveend') {
      cb();
    }
    return map;
  },
  on() {
    return map;
  },
  getZoom() {
    return currentZoom;
  },
  removeLayer(layer) {
    mapCalls.removed.push(layer);
    mapLayers.delete(layer);
    return map;
  },
  hasLayer(layer) {
    return mapLayers.has(layer);
  },
  createPane() {
    return {};
  },
  getPane(name) {
    return { name, style: {} };
  },
  getContainer() {
    if (mapContainerNode === null) {
      mapContainerNode = document.createElement('div');
    }
    return mapContainerNode;
  },
  latLngToContainerPoint(latlng) {
    return {
      x: (latlng.lng - PROJECTION_ORIGIN.lng) * PIXELS_PER_DEGREE,
      y: (PROJECTION_ORIGIN.lat - latlng.lat) * PIXELS_PER_DEGREE
    };
  },
  containerPointToLatLng(point) {
    return {
      lat: PROJECTION_ORIGIN.lat - point.y / PIXELS_PER_DEGREE,
      lng: PROJECTION_ORIGIN.lng + point.x / PIXELS_PER_DEGREE
    };
  },
  containerPointToLayerPoint(point) {
    return point;
  },
  mouseEventToContainerPoint(event) {
    return { x: event.clientX, y: event.clientY };
  },
  addLayer(layer) {
    mapCalls.added.push(layer);
    mapLayers.add(layer);
    return map;
  }
};

const built = { polylines: [], circleMarkers: [], groups: [], polygons: [], geojsonGroups: [], renderers: [] };
// Попапы объектов карты теперь часть UX: стенд считает привязки и сохраняет
// контент, чтобы проверить наличие кнопки «Спросить у AI-ассистента».
const popupBinds = { count: 0 };

// Текст попапа слоя: bindPopup принимает и строку, и функцию (Leaflet вызывает
// её при открытии), поэтому стенд умеет оба варианта.
function popupContent(layer) {
  if (!layer || !layer.popup) {
    return '';
  }
  const content = layer.popup.content;
  try {
    return typeof content === 'function' ? String(content()) : String(content);
  } catch (error) {
    return '';
  }
}

function makePath(kind, latlngs, options) {
  const handlers = new Map();
  const layer = {
    kind,
    latlngs,
    options,
    tooltip: null,
    styles: [],
    popup: null,
    bindPopup: (content, popupOptions) => {
      popupBinds.count += 1;
      layer.popup = { content, options: popupOptions };
      return layer;
    },
    bindTooltip(content, tooltipOptions) {
      layer.tooltip = { content, options: tooltipOptions };
      return layer;
    },
    openTooltip: () => layer,
    closeTooltip: () => layer,
    on(event, callback) {
      handlers.set(event, callback);
      return layer;
    },
    // Стенд «нажимает» на слой так же, как Leaflet: вызывает обработчик click.
    fire(event) {
      const callback = handlers.get(event);
      if (typeof callback === 'function') {
        callback({ type: event, target: layer });
      }
      return layer;
    },
    setPopupContent: () => layer,
    openPopup: () => layer,
    setStyle(style) {
      layer.styles.push(style);
      return layer;
    },
    addTo(target) {
      if (target === map) {
        map.addLayer(layer);
      } else {
        target.children.push(layer);
      }
      return layer;
    }
  };

  if (kind === 'polyline') {
    for (const pair of latlngs) {
      new LatLng(Number(pair[0]), Number(pair[1]));
    }
    built.polylines.push(layer);
  } else if (kind === 'polygon') {
    // Полигон SODIR: координаты в стенде не разбираются, важен только сам факт
    // слоя — на него app.js вешает обработчик клика.
    built.polygons.push(layer);
  } else {
    // circleMarker принимает и пару [lat, lng], и готовый LatLng (так его
    // вызывает pointToLayer в слоях SODIR).
    const lat = Array.isArray(latlngs) ? Number(latlngs[0]) : Number(latlngs.lat);
    const lng = Array.isArray(latlngs) ? Number(latlngs[1]) : Number(latlngs.lng);
    new LatLng(lat, lng);
    built.circleMarkers.push(layer);
  }

  return layer;
}

const L = {
  map: () => map,
  // Базовый слой: 'load' считаем уже случившимся, иначе вводный перелёт
  // стартовал бы только по fallback-таймауту (1.5 с) — дольше окна проверки.
  tileLayer() {
    const layer = {
      once(event, cb) {
        if (event === 'load') {
          cb();
        }
        return layer;
      },
      addTo: () => layer
    };
    return layer;
  },
  point: (x, y) => ({ x, y }),
  Icon: { Default: {} },
  layerGroup() {
    const group = {
      children: [],
      addTo(target) {
        built.groups.push(group);
        target.addLayer(group);
        return group;
      }
    };
    return group;
  },
  polyline: (latlngs, options) => makePath('polyline', latlngs, options),
  circleMarker: (latlng, options) => makePath('circleMarker', latlng, options),
  // Canvas-рендерер Leaflet: в стенде важно только то, что рендерер помнит свой
  // пейн и попадает на карту отдельным слоем (в Leaflet его добавляет
  // map.getRenderer через addLayer — поэтому снятие слоя стволов должно снимать
  // и рендерер, иначе его <canvas> остаётся в DOM).
  canvas(options) {
    const renderer = {
      kind: 'canvasRenderer',
      options: options || {},
      addTo(target) {
        target.addLayer(renderer);
        return renderer;
      }
    };
    built.renderers.push(renderer);
    return renderer;
  },
  // GeoJSON-заглушка: точки строятся через pointToLayer, остальные фичи — как
  // полигоны. Группа кладёт на карту детей и их canvas-рендерер, как Leaflet.
  geoJSON(geojson, options) {
    const opts = options || {};
    const group = {
      kind: 'geojson',
      options: opts,
      children: [],
      addTo(target) {
        target.addLayer(group);
        for (const child of group.children) {
          const renderer = child.options ? child.options.renderer : null;
          if (renderer && !target.hasLayer(renderer)) {
            target.addLayer(renderer);
          }
          if (!target.hasLayer(child)) {
            target.addLayer(child);
          }
        }
        return group;
      }
    };

    const features = geojson && Array.isArray(geojson.features) ? geojson.features : [];
    for (const feature of features) {
      const geometry = feature.geometry || {};
      let layer = null;
      if (typeof opts.pointToLayer === 'function' && geometry.type === 'Point') {
        const coords = Array.isArray(geometry.coordinates) ? geometry.coordinates : [];
        layer = opts.pointToLayer(feature, new LatLng(Number(coords[1]), Number(coords[0])));
      } else if (Array.isArray(geometry.coordinates)) {
        layer = makePath('polygon', [], opts.style);
      }
      if (layer === null) {
        continue;
      }
      group.children.push(layer);
      if (typeof opts.onEachFeature === 'function') {
        opts.onEachFeature(feature, layer);
      }
    }

    built.geojsonGroups.push(group);
    return group;
  },
  latLngBounds
};
// Данные стенда: в сценарии mixed битые и валидные скважины идут вперемешку.
// Код НПД в стенде совпадает с wellId; API адресует траектории и отчёты кодом НПД.
const wells = [
  { wellId: 1, npdWellBoreCode: 1, name: 'ok-full', field: 'Volve', latitude: 58.4412, longitude: 1.8541, tdMd: 3200, tdTvd: 2500 },
  { wellId: 2, npdWellBoreCode: 2, name: 'bad-coords', field: 'Volve', latitude: 'oops', longitude: null, tdMd: null, tdTvd: null },
  { wellId: 3, npdWellBoreCode: 3, name: 'http-500', field: 'Volve', latitude: 58.4413, longitude: 1.8542, tdMd: null, tdTvd: null },
  { wellId: 4, npdWellBoreCode: 4, name: 'single-point', field: 'Volve', latitude: 58.4414, longitude: 1.8543, tdMd: 100, tdTvd: 90 }
];

const trajectories = {
  1: [
    { md: 3000, latitude: 58.46, longitude: 1.89 },
    { md: 0, latitude: 58.4412, longitude: 1.8541 },
    { md: 1500, latitude: 58.45, longitude: 1.87 }
  ],
  3: 'HTTP500',
  4: [
    { md: 0, latitude: 58.4414, longitude: 1.8543 },
    { md: 100, latitude: null, longitude: null }
  ]
};

// Помесячные данные для сценария autoselect: у скважины 1 (ok-full) максимальная
// суммарная нефть, у скважины 4 — небольшая, у скважины 3 добычи нет вовсе.
// Остальные сценарии получают пустой список, чтобы автовыбор не мешал их проверкам.
const monthlyStub = {
  1: [
    { year: 2008, month: 1, oilVolSum: 150000, waterVolSum: 1000 },
    { year: 2008, month: 2, oilVolSum: 90000, waterVolSum: 2000 }
  ],
  3: [],
  4: [{ year: 2009, month: 5, oilVolSum: 25, waterVolSum: 0 }]
};

if (scenario === 'empty') {
  wells.length = 0;
  wells.push(
    { wellId: 9, npdWellBoreCode: 9, name: 'no-coords', field: 'Volve' },
    { wellId: 10, npdWellBoreCode: 10, name: 'null-coords', field: 'Volve', latitude: null, longitude: null }
  );
  trajectories[9] = [];
  trajectories[10] = [{ md: 0, latitude: null, longitude: null }];
}

const expected = scenario === 'empty'
  ? { setView: 2, flyTo: 0, polyline: 0, groups: 0, markers: 0 }
  : { setView: 1, flyTo: 1, polyline: 2, groups: 2, markers: 3 };

// Данные SODIR для сценария sodir. Контейнерные пиксели стенда линейны:
// x = lng * PIXELS_PER_DEGREE, y = (PROJECTION_ORIGIN.lat - lat) * PIXELS_PER_DEGREE.
// Ствол A лежит внутри полигона месторождения (клик по кружку должен выиграть у
// полигона), ствол B — вне его (клик мимо кружков остаётся полигону).
const sodirPoints = {
  A: { lat: 58.5, lng: 1.5, containerPoint: { x: 1500, y: 1500 } },
  B: { lat: 58.3, lng: 1.7, containerPoint: { x: 1700, y: 1700 } }
};
const sodirDataset = {
  licences: {
    type: 'FeatureCollection',
    features: [
      {
        type: 'Feature',
        properties: { name: 'PL001', status: 'ACTIVE', mainArea: 'North Sea', phaseCurrent: 'Production' },
        geometry: {
          type: 'Polygon',
          coordinates: [[[1.8, 58.7], [2.0, 58.7], [2.0, 58.9], [1.8, 58.9], [1.8, 58.7]]]
        }
      }
    ]
  },
  fields: {
    type: 'FeatureCollection',
    features: [
      {
        type: 'Feature',
        properties: {
          fieldName: 'Fray',
          currentActivityStatus: 'Producing',
          mainArea: 'North Sea',
          hcType: 'Oil'
        },
        geometry: {
          type: 'Polygon',
          coordinates: [[[1.4, 58.4], [1.6, 58.4], [1.6, 58.6], [1.4, 58.6], [1.4, 58.4]]]
        }
      }
    ]
  },
  wellbores: {
    type: 'FeatureCollection',
    features: [
      {
        type: 'Feature',
        properties: { wellboreName: 'WB-A', purpose: 'PRODUCTION', fieldName: 'Fray', npdidWellbore: '1' },
        geometry: { type: 'Point', coordinates: [sodirPoints.A.lng, sodirPoints.A.lat] }
      },
      {
        type: 'Feature',
        properties: { wellboreName: 'WB-B', purpose: 'WILDCAT', fieldName: 'Fray', npdidWellbore: '2' },
        geometry: { type: 'Point', coordinates: [sodirPoints.B.lng, sodirPoints.B.lat] }
      }
    ]
  }
};
if (scenario === 'sodir') {
  // Кружки стволов, как и устья Volve, попадают в mapCalls.added.
  expected.markers += sodirDataset.wellbores.features.length;
}

function response(data, ok) {
  return { ok: ok !== false, status: ok === false ? 500 : 200, json: async () => data };
}

globalThis.fetch = async (url) => {
  if (url === '/api/wells') {
    return response(wells);
  }

  const match = /^\/api\/wells\/(\d+)\/trajectory$/.exec(url);
  if (match) {
    // В стенде код НПД совпадает с wellId, поэтому ключи trajectories не меняются.
    const payload = trajectories[Number(match[1])];
    return payload === 'HTTP500' ? response({}, false) : response(payload ?? []);
  }

  if (url.startsWith('/api/Analytics/monthly')) {
    if (scenario !== 'autoselect') {
      return response([]);
    }

    const wellId = Number((/wellId=(\d+)/.exec(url) || [])[1]);
    return response(monthlyStub[wellId] ?? []);
  }

  if (url === '/api/Analytics/summary') {
    return response({ totalOilVol: 0 });
  }

  if (scenario === 'sodir') {
    if (url === '/api/sodir/licences') {
      return response(sodirDataset.licences);
    }
    if (url === '/api/sodir/fields') {
      return response(sodirDataset.fields);
    }
    if (url === '/api/sodir/wellbores') {
      return response(sodirDataset.wellbores);
    }
  }

  return response({}, false);
};

globalThis.L = L;
globalThis.console = sandboxConsole;
globalThis.window = globalThis;
// app.js подписывается на resize окна — в Node этого API нет, ставим пустую заглушку.
globalThis.addEventListener = () => {};
globalThis.sessionStorage = { getItem: () => null, setItem: () => {} };
// Счётчик инициализаций графика: автовыбор обязан отрисовать график, а сценарий
// без данных — не должен.
const chartInits = { count: 0 };
globalThis.echarts = {
  init: () => {
    chartInits.count += 1;
    return { setOption() {}, dispose() {} };
  }
};
globalThis.document = (() => {
  // Состояние узлов живёт между обращениями: панель, сводка и список проверяются
  // как настоящий DOM, а не как одноразовые заглушки.
  const nodes = new Map();

  function createNode(id) {
    const node = {
      id,
      attrs: {},
      classes: new Set(),
      children: [],
      childElementCount: 0,
      className: '',
      hidden: true,
      textContent: '',
      innerHTML: '',
      style: {},
      // Слушатели запоминаются: сценарий sodir сам «нажимает» чекбоксы слоёв
      // и кликает по контейнеру карты.
      listeners: [],
      addEventListener(type, callback, capture) {
        node.listeners.push({ type, callback, capture: Boolean(capture) });
      },
      fire(type, event) {
        for (const entry of node.listeners) {
          if (entry.type === type) {
            entry.callback(event);
          }
        }
      },
      // Узлы стенда не в дереве: ближайшего элемента с классом нет.
      closest: () => null,
      querySelectorAll: () => [],
      appendChild(child) {
        node.children.push(child);
        node.childElementCount = node.children.length;
        return child;
      },
      append(...children) {
        for (const child of children) {
          node.appendChild(child);
        }
      },
      contains: () => false,
      focus() {},
      setAttribute(name, value) {
        node.attrs[name] = String(value);
      },
      getAttribute(name) {
        return Object.prototype.hasOwnProperty.call(node.attrs, name) ? node.attrs[name] : null;
      }
    };

    node.classList = {
      add: (name) => node.classes.add(name),
      remove: (name) => node.classes.delete(name),
      contains: (name) => node.classes.has(name),
      toggle: () => {}
    };

    return node;
  }

  return {
    // Кнопки закрытия в разметке нет в заглушке: app.js должен это переживать.
    getElementById(id) {
      if (id === 'panel-close') {
        return null;
      }
      if (!nodes.has(id)) {
        nodes.set(id, createNode(id));
      }
      return nodes.get(id);
    },
    // Чат собирает сообщения через createElement/appendChild — минимальная
    // заглушка узла, чтобы app.js инициализировался в песочнице без браузера.
    createElement(tag) {
      return createNode('el-' + String(tag));
    },
    addEventListener() {}
  };
})();

// Разметка index.html: все три чекбокса слоёв SODIR отмечены по умолчанию.
// app.js читает их состояние сразу при инициализации карты.
for (const id of ['toggle-licences', 'toggle-fields', 'toggle-wellbores']) {
  document.getElementById(id).checked = true;
}

// Сначала общий модуль, затем карта.
vm.runInThisContext(fs.readFileSync(commonJsPath, 'utf8'), { filename: 'common.js' });
vm.runInThisContext(fs.readFileSync(appJsPath, 'utf8'), { filename: 'app.js' });

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

// Сценарий select: выбор скважины кликом по трём объектам карты (устье, линия,
// забой), сводка и список в правой панели, повторный клик снимает выбор.
async function checkSelection(problems) {
  const panel = document.getElementById('panel');
  const title = document.getElementById('panel-title');
  const summary = document.getElementById('well-summary');
  const list = document.getElementById('well-list');

  const lastStyle = (layer) => layer.styles[layer.styles.length - 1] || {};

  // 1. Попапы объектов Volve содержат кнопку «Спросить у AI-ассистента»,
  //    а внешних ссылок FactMaps в них нет.
  if (popupBinds.count === 0) {
    problems.push('у объектов Volve не привязан попап');
  }
  const wellheadPopup = popupContent(built.circleMarkers[0]);
  if (wellheadPopup.indexOf('popup-ask-ai-btn') === -1 ||
      wellheadPopup.indexOf('Спросить у AI-ассистента') === -1) {
    problems.push('в попапе скважины Volve нет кнопки «Спросить у AI-ассистента»');
  }
  if (/FactMaps/i.test(wellheadPopup)) {
    problems.push('в попапе скважины Volve осталась ссылка FactMaps');
  }
  const trajectoryPopup = popupContent(built.polylines[1]);
  if (trajectoryPopup.indexOf('popup-ask-ai-btn') === -1) {
    problems.push('в попапе траектории Volve нет кнопки «Спросить у AI-ассистента»');
  }

  // 2. До выбора скважины карточка пуста: на десктопе сайдбар всегда виден и
  //    открыт по умолчанию на вкладке «AI-ассистент», а список скважин уже построен.
  if (title.textContent.indexOf('ok-full') !== -1) {
    problems.push('карточка заполнена до выбора скважины');
  }

  const rows = (list.innerHTML.match(/data-well-id=/g) || []).length;
  if (rows !== expected.markers) {
    problems.push('в списке скважин ' + rows + ' строк, ожидалось ' + expected.markers);
  }

  // 3. Клик по устью выбирает скважину: панель, сводка, отчёт, бирюзовая подсветка.
  const wellhead = built.circleMarkers[0];
  wellhead.fire('click');
  await sleep(50);

  if (!panel.classList.contains('open')) {
    problems.push('клик по устью не открыл панель');
  }
  if (title.textContent.indexOf('ok-full') === -1) {
    problems.push('в заголовке панели не та скважина: ' + JSON.stringify(title.textContent));
  }
  if (summary.hidden || summary.innerHTML.indexOf('Добыча нефти (суммарно)') === -1) {
    problems.push('карточка сводки не заполнена');
  }
  if (summary.innerHTML.indexOf('/api/Reports/wells/1.xlsx') === -1) {
    problems.push('в сводке нет ссылки «Скачать отчёт (Excel)»');
  }
  if (lastStyle(wellhead).fillColor !== '#2dd4bf') {
    problems.push('устье выбранной скважины не подсвечено бирюзой');
  }

  const highlighted = built.polylines.filter((line) =>
    line.styles.some((style) => style.color === '#2dd4bf'));
  if (highlighted.length !== 1) {
    problems.push('бирюзой подсвечено ' + highlighted.length + ' линий, ожидалась 1');
  } else if (lastStyle(highlighted[0]).weight !== 3) {
    problems.push('подсветка линии не даёт +1 px: ' + JSON.stringify(lastStyle(highlighted[0])));
  }

  // 4. Повторный клик по той же скважине снимает выбор и очищает карточку
  //    (на десктопе сам сайдбар остаётся видимым).
  wellhead.fire('click');
  await sleep(250);
  if (title.textContent.indexOf('ok-full') !== -1 || !summary.hidden) {
    problems.push('повторный клик по скважине не снял выбор');
  }

  // 5. Забой (конечная точка траектории) выбирает ту же скважину.
  const bottom = built.circleMarkers.find((marker) =>
    marker.tooltip !== null && /забой, 3\s000 м/.test(String(marker.tooltip.content)));
  if (!bottom) {
    problems.push('подпись забоя не построена по MD из данных');
  } else {
    bottom.fire('click');
    await sleep(50);
    if (!panel.classList.contains('open') || title.textContent.indexOf('ok-full') === -1) {
      problems.push('клик по забою не выбрал скважину');
    }
  }

  // 6. Выбор другой скважины снимает подсветку прежней.
  built.circleMarkers[2].fire('click');
  await sleep(50);
  if (title.textContent.indexOf('single-point') === -1) {
    problems.push('выбор не переключился на другую скважину');
  }
  if (lastStyle(wellhead).fillColor !== '#e8a13c') {
    problems.push('подсветка прежней скважины не снята');
  }

  // 7. Линия траектории — тоже точка выбора (приоритет ниже устья, но работает).
  built.polylines[1].fire('click');
  await sleep(50);
  if (!panel.classList.contains('open') || title.textContent.indexOf('ok-full') === -1) {
    problems.push('клик по линии не выбрал скважину');
  }
}

// Сценарий autoselect: после прилёта панель открывается сама и показывает скважину
// с максимальной суммарной нефтью (wellId=1); нулевая добыча не выбирается.
async function checkAutoSelect(problems) {
  const panel = document.getElementById('panel');
  const title = document.getElementById('panel-title');
  const summary = document.getElementById('well-summary');

  // Автовыбор ждёт промис предзагрузки помесячных данных — даём ему такт.
  for (let attempt = 0; attempt < 40 && !panel.classList.contains('open'); attempt += 1) {
    await sleep(25);
  }

  if (!panel.classList.contains('open')) {
    problems.push('после прилёта панель не открылась автоматически');
  }
  if (title.textContent.indexOf('ok-full') === -1) {
    problems.push('автовыбор показал не ту скважину: ' + JSON.stringify(title.textContent));
  }
  if (chartInits.count !== 1) {
    problems.push('график автовыбора не отрисован: init=' + chartInits.count);
  }
  if (summary.hidden || summary.innerHTML.indexOf('Добыча нефти (суммарно)') === -1) {
    problems.push('сводка автовыбора не заполнена');
  }

  const wellhead = built.circleMarkers[0];
  const headStyle = wellhead.styles[wellhead.styles.length - 1] || {};
  if (headStyle.fillColor !== '#2dd4bf') {
    problems.push('устье автовыбранной скважины не подсвечено бирюзой');
  }

  const highlighted = built.polylines.filter((line) =>
    line.styles.some((style) => style.color === '#2dd4bf'));
  if (highlighted.length !== 1) {
    problems.push('автовыбор подсветил ' + highlighted.length + ' линий, ожидалась 1');
  }
}

// Цель клика, лежащая в пейне Leaflet: SVG-путь полигона (интерактивный) или
// неинтерактивная подложка. Повторяет то, что app.js читает через closest().
function paneTarget(paneClass, interactive) {
  return {
    classList: {
      contains: (name) => interactive === true && name === 'leaflet-interactive'
    },
    closest(selector) {
      if (selector === '.leaflet-map-pane') {
        return {};
      }
      if (selector === '.leaflet-pane') {
        return { classList: { contains: (name) => name === paneClass } };
      }
      return null;
    }
  };
}

// Сценарий sodir: клики по кружкам стволов считаются по координатам (canvas
// пропускает DOM-события, см. style.css), кружок выигрывает у полигона под ним,
// клик мимо кружков остаётся полигону, а снятая галочка слоя сразу убирает с
// карты и группу слоя, и его canvas-рендерер.
async function checkSodir(problems) {
  const title = document.getElementById('panel-title');
  const container = map.getContainer();

  const clickAt = (point, target) => {
    const result = { stopped: 0 };
    container.fire('click', {
      clientX: point.x,
      clientY: point.y,
      target: target || container,
      stopPropagation() { result.stopped += 1; }
    });
    return result;
  };

  // 1. Canvas стволов создан в отдельном пейне: именно он перекрывает полигоны
  //    лицензий (210) и месторождений (220), если не пропускает DOM-события.
  const renderer = built.renderers[0];
  if (!renderer || renderer.options.pane !== 'wellbores') {
    problems.push('canvas стволов создан не в пейне wellbores: ' + JSON.stringify(renderer && renderer.options));
  }

  const wellboreGroup = built.geojsonGroups.find((group) =>
    group.children.some((child) => child.kind === 'circleMarker'));
  if (!wellboreGroup) {
    problems.push('слой стволов SODIR не построен');
    return;
  }

  // 1а. В попапе ствола SODIR есть кнопка «Спросить у AI-ассистента».
  const wellborePopup = wellboreGroup.children
    .map((child) => popupContent(child))
    .find((html) => html.indexOf('WB-A') !== -1) || '';
  if (wellborePopup.indexOf('popup-ask-ai-btn') === -1 ||
      wellborePopup.indexOf('data-ask-type="wellbore"') === -1) {
    problems.push('в попапе ствола SODIR нет кнопки «Спросить у AI-ассистента»');
  }

  // 2. Клик по кружку ствола открывает карточку ствола.
  const onWellbore = clickAt(sodirPoints.A.containerPoint);
  if (onWellbore.stopped !== 1) {
    problems.push('клик по кружку ствола не перехвачен: stopPropagation=' + onWellbore.stopped);
  }
  if (title.textContent.indexOf('WB-A') === -1) {
    problems.push('клик по кружку ствола не открыл карточку: ' + JSON.stringify(title.textContent));
  }

  // 3. Клик мимо кружков не перехватывается: полигон месторождения получает
  //    свой клик и открывает карточку поля.
  const fieldGroup = built.geojsonGroups[1];
  const fieldLayer = fieldGroup && fieldGroup.children.length > 0 ? fieldGroup.children[0] : null;
  const onEmpty = clickAt({ x: 1450, y: 1450 }, paneTarget('leaflet-fields-pane', true));
  if (onEmpty.stopped !== 0) {
    problems.push('клик мимо кружков перехвачен стволами: полигон стал некликабельным');
  }
  if (fieldLayer === null) {
    problems.push('слой месторождений SODIR не построен');
  } else {
    const fieldPopup = popupContent(fieldLayer);
    if (fieldPopup.indexOf('popup-ask-ai-btn') === -1) {
      problems.push('в попапе месторождения SODIR нет кнопки «Спросить у AI-ассистента»');
    }
    fieldLayer.fire('click');
    if (title.textContent.indexOf('Fray') === -1) {
      problems.push('клик по полигону месторождения не открыл карточку: ' + JSON.stringify(title.textContent));
    }
  }

  // 4. Кружок внутри полигона выигрывает у полигона: открывается карточка ствола.
  const overPolygon = clickAt(sodirPoints.A.containerPoint, paneTarget('leaflet-fields-pane', true));
  if (overPolygon.stopped !== 1 || title.textContent.indexOf('WB-A') === -1) {
    problems.push('клик по кружку внутри полигона не выбрал ствол: ' + JSON.stringify(title.textContent));
  }

  // 5. Приоритет объектов Volve (их пейн выше стволов) и интерфейса сохранён.
  const overVolve = clickAt(sodirPoints.A.containerPoint, paneTarget('leaflet-overlay-pane', true));
  if (overVolve.stopped !== 0) {
    problems.push('стволы SODIR перехватили клик по объекту Volve');
  }
  const overDrawer = clickAt(sodirPoints.A.containerPoint, {
    classList: { contains: () => false },
    closest: () => null
  });
  if (overDrawer.stopped !== 0) {
    problems.push('стволы SODIR перехватили клик по сайдбару месторождений');
  }

  // 6. Снятая галочка «Скважины SODIR» сразу убирает и слой, и его canvas.
  const toggle = document.getElementById('toggle-wellbores');
  toggle.checked = false;
  toggle.fire('change', {});
  if (map.hasLayer(wellboreGroup)) {
    problems.push('снятая галочка не сняла слой стволов с карты');
  }
  if (map.hasLayer(renderer)) {
    problems.push('снятая галочка оставила canvas-рендерер стволов на карте');
  }
  const afterOff = clickAt(sodirPoints.A.containerPoint);
  if (afterOff.stopped !== 0) {
    problems.push('выключенный слой стволов продолжает перехватывать клики');
  }

  // 7. Возврат галочки возвращает слой и его canvas на карту.
  toggle.checked = true;
  toggle.fire('change', {});
  if (!map.hasLayer(wellboreGroup) || !map.hasLayer(renderer)) {
    problems.push('включённая галочка не вернула слой стволов и его canvas на карту');
  }
}

setTimeout(async () => {
  const problems = [];

  // 1. Карта жива: нейтральный вид выставлен до данных.
  if (mapCalls.setView.length !== expected.setView) {
    problems.push('ожидалось setView=' + expected.setView + ', получено ' + mapCalls.setView.length);
  }

  // 2. Вводная анимация: перелёт к кусту скважин (или нейтральный вид без валидных точек).
  if (mapCalls.flyTo.length !== expected.flyTo) {
    problems.push('ожидалось flyTo=' + expected.flyTo + ', получено ' + mapCalls.flyTo.length);
  }

  // 3. Слои: траектория = пара слоёв (широкий + тонкий), строится при 2+ валидных точках.
  if (built.polylines.length !== expected.polyline) {
    problems.push('ожидалось polyline=' + expected.polyline + ', получено ' + built.polylines.length);
  }
  if (built.groups.length !== expected.groups) {
    problems.push('ожидалось групп траекторий ' + expected.groups + ', получено ' + built.groups.length);
  }

  // 4. Маркеры устьев: только по валидным координатам.
  const wellheadMarkers = mapCalls.added.filter((layer) => layer.kind === 'circleMarker');
  if (wellheadMarkers.length !== expected.markers) {
    problems.push('ожидалось маркеров устьев ' + expected.markers + ', получено ' + wellheadMarkers.length);
  }

  // 5. Перелёт наводится на куст скважин с зумом 14 (на 13 устья сливаются в пятно).
  if (expected.flyTo === 1) {
    const fly = mapCalls.flyTo[0];
    if (fly.zoom !== 14) {
      problems.push('ожидался перелёт с зумом 14, получено ' + fly.zoom);
    }
    if (!(fly.center.lat >= 58.44 && fly.center.lat <= 58.46 && fly.center.lng >= 1.85 && fly.center.lng <= 1.9)) {
      problems.push('перелёт не наведён на куст скважин: ' + JSON.stringify(fly.center));
    }
  }

  // 6. Сломанная скважина логируется отдельно и не мешает остальным.
  const text = warnings.join('\n');
  if (scenario === 'mixed') {
    if (!/bad-coords[\s\S]*некорректные координаты/.test(text)) {
      problems.push('нет предупреждения о битых координатах устья');
    }
    if (!/http-500[\s\S]*не добавлена/.test(text)) {
      problems.push('нет предупреждения об ошибке траектории (HTTP 500)');
    }
  }

  // 7. Выбор скважины: клик по устью, линии и забою, сводка и список в панели.
  if (scenario === 'select') {
    await checkSelection(problems);
  }

  // 8. Автовыбор самой добывающей скважины после прилёта.
  if (scenario === 'autoselect') {
    await checkAutoSelect(problems);
  }

  // 9. Слои SODIR: клик по кружку ствола и снятие галочки слоя.
  if (scenario === 'sodir') {
    await checkSodir(problems);
  }

  // 10. Без данных о добыче автовыбора нет: скважина не выбрана, график не создаётся.
  if (scenario === 'empty') {
    const title = document.getElementById('panel-title');
    if (title.textContent.indexOf('no-coords') !== -1 || title.textContent.indexOf('null-coords') !== -1) {
      problems.push('в сценарии без данных скважина выбрана автоматически');
    }
    if (chartInits.count !== 0) {
      problems.push('в сценарии без данных отрисован график: ' + chartInits.count);
    }
  }

  // Внешние ссылки FactMaps убраны из всех попапов карты.
  const factMapsFound = [...built.polygons, ...built.circleMarkers, ...built.polylines]
    .some((layer) => /FactMaps/i.test(popupContent(layer)));
  if (factMapsFound) {
    problems.push('в попапах карты осталась ссылка FactMaps');
  }

  if (/ERROR:/.test(text)) {
    problems.push('инициализация карты завершилась ошибкой: ' + text);
  }

  console.log('scenario=' + scenario + ': polyline=' + built.polylines.length +
    ', groups=' + built.groups.length + ', wellheadMarkers=' + wellheadMarkers.length +
    ', setView=' + mapCalls.setView.length + ', flyTo=' + mapCalls.flyTo.length);

  if (problems.length > 0) {
    console.log('FAIL scenario=' + scenario);
    for (const problem of problems) {
      console.log(' - ' + problem);
    }
    console.log('--- консоль страницы ---');
    console.log(text || '(пусто)');
    process.exit(1);
  }

  console.log('OK scenario=' + scenario);
  if (mapCalls.flyTo.length > 0) {
    console.log('   flyTo=' + JSON.stringify(mapCalls.flyTo[0].center) + ', zoom=' + mapCalls.flyTo[0].zoom);
  }
  process.exit(0);
}, 1000);
