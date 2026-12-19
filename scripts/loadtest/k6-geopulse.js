// GeoPulse load & chaos scenarios for k6.
//
// Run without installing k6 on the host:
//
//   docker run --rm -i --add-host=host.docker.internal:host-gateway \
//     -e BASE_URL=http://host.docker.internal:5146 \
//     -e SCENARIO=read \
//     grafana/k6 run - < scripts/loadtest/k6-geopulse.js
//
// SCENARIO values:
//   read                 - stage 1: 5 -> 25 VUs, mixed PostgreSQL/ClickHouse/ClosedXML reads
//   forecast             - stage 2: concurrent /api/forecast requests (ONNX + Arps/WOR)
//   stampede-summary     - stage 1 cache check: 50 simultaneous cold /api/Analytics/summary
//   stampede-wells       - stage 1 semaphore check: 7 distinct cold monthly queries
//   rag-search           - stage 4a: /api/documents/search traffic for RAG step metrics
//   rag-burst            - stage 4b: 25 simultaneous /api/documents/ask requests from one VU/IP
//   chaos                - stage 5: probes /health, /api/wells and /api/Analytics/summary
//
// The script is intentionally dependency-free: it uses only k6 built-ins.
// `setup()` discovers which well IDs are producers (OP) and which are injectors (WI), so the
// forecast scenario does not hard-code a potentially stale WITSML/DB id.

import http from 'k6/http';
import { check, sleep } from 'k6';
import { Counter, Rate, Trend } from 'k6/metrics';

const BASE_URL = (__ENV.BASE_URL || 'http://host.docker.internal:5146').replace(/\/+$/, '');
const SCENARIO = (__ENV.SCENARIO || 'read').toLowerCase();

const WELL_CODE = __ENV.WELL_CODE || '5351';
const WELL_CODES = (__ENV.WELL_CODES || '5351,5599,5693,5769,7078,7289,7405')
  .split(',')
  .map((value) => value.trim())
  .filter((value) => value.length > 0);

const READ_START_VUS = Number(__ENV.READ_START_VUS || 5);
const READ_VUS = Number(__ENV.READ_VUS || 25);
const READ_RAMP_SECONDS = Number(__ENV.READ_RAMP_SECONDS || 60);
const READ_HOLD_SECONDS = Number(__ENV.READ_HOLD_SECONDS || 60);

const FORECAST_START_VUS = Number(__ENV.FORECAST_START_VUS || 1);
const FORECAST_VUS = Number(__ENV.FORECAST_VUS || 2);
const FORECAST_RAMP_SECONDS = Number(__ENV.FORECAST_RAMP_SECONDS || 30);
const FORECAST_HOLD_SECONDS = Number(__ENV.FORECAST_HOLD_SECONDS || 90);
const FORECAST_NEGATIVE_EVERY = Number(__ENV.FORECAST_NEGATIVE_EVERY || 20);

const RAG_SEARCH_VUS = Number(__ENV.RAG_SEARCH_VUS || 2);
const RAG_SEARCH_DURATION_SECONDS = Number(__ENV.RAG_SEARCH_DURATION_SECONDS || 60);
const RAG_BURST_MODE = (__ENV.RAG_BURST_MODE || 'dry').toLowerCase();
const RAG_BURST_QUESTION = __ENV.RAG_BURST_QUESTION || 'Привет! Что ты умеешь?';
const RAG_BURST_COOLDOWN_SECONDS = Number(__ENV.RAG_BURST_COOLDOWN_SECONDS || 65);
const RATE_LIMIT_IP = __ENV.RATE_LIMIT_IP || '';

const CACHE_COOLDOWN_SECONDS = Number(__ENV.CACHE_COOLDOWN_SECONDS || 35);
const CHAOS_DURATION_SECONDS = Number(__ENV.CHAOS_DURATION_SECONDS || 120);

// Per-endpoint p95 guardrails. Override them after the single-VU baseline run.
const READ_P95_WELLS_MS = Number(__ENV.READ_P95_WELLS_MS || 1000);
const READ_P95_TRAJECTORY_MS = Number(__ENV.READ_P95_TRAJECTORY_MS || 1000);
const READ_P95_PRODUCTION_MS = Number(__ENV.READ_P95_PRODUCTION_MS || 1500);
const READ_P95_ANALYTICS_MS = Number(__ENV.READ_P95_ANALYTICS_MS || 2000);
const READ_P95_REPORT_MS = Number(__ENV.READ_P95_REPORT_MS || 5000);
// Field-level forecast aggregates all producer wells: 5 wells x 2 ONNX models x 6 recursive
// steps, so single-digit seconds are expected on a 1-vCPU VPS. Keep this as an outlier guardrail,
// not a latency SLO; report the measured p95 in the article.
const FORECAST_P95_MS = Number(__ENV.FORECAST_P95_MS || 30000);
const RAG_SEARCH_P95_MS = Number(__ENV.RAG_SEARCH_P95_MS || 5000);

const reportBytes = new Trend('report_response_bytes');
const rateLimitAccepted = new Rate('rate_limit_accepted');
const rateLimit429 = new Rate('rate_limit_429');
const rateLimitUnexpected = new Rate('rate_limit_unexpected');
const chaosAnalytics200 = new Counter('chaos_analytics_200');
const chaosAnalytics500 = new Counter('chaos_analytics_500');
const chaosAnalyticsUnexpected = new Counter('chaos_analytics_unexpected');

const FORECAST_WINDOWS = [
  { arpsStart: '2008-01', arpsEnd: '2010-12', worStart: '2009-01', worEnd: '2012-12' },
  { arpsStart: '2009-01', arpsEnd: '2011-12', worStart: '2010-01', worEnd: '2013-12' },
  { arpsStart: '2010-01', arpsEnd: '2012-12', worStart: '2011-01', worEnd: '2014-12' },
];

const RAG_SEARCH_QUESTIONS = [
  'reservoir properties of the Volve field',
  'gas lift equipment on Volve',
  'water injection strategy on Volve',
  'development plan and subsea wells on Volve',
];

function scenarioOptions() {
  if (SCENARIO === 'forecast') {
    return {
      scenarios: {
        forecast_mix: {
          executor: 'ramping-vus',
          startVUs: 0,
          stages: [
            { duration: '15s', target: FORECAST_START_VUS },
            { duration: `${FORECAST_RAMP_SECONDS}s`, target: FORECAST_VUS },
            { duration: `${FORECAST_HOLD_SECONDS}s`, target: FORECAST_VUS },
            { duration: '15s', target: 0 },
          ],
          gracefulRampDown: '15s',
          exec: 'forecastMix',
          tags: { scenario: 'forecast' },
        },
      },
      thresholds: {
        http_req_failed: ['rate<0.01'],
        checks: ['rate>0.99'],
        [`http_req_duration{endpoint:forecast}`]: [`p(95)<${FORECAST_P95_MS}`],
      },
    };
  }

  if (SCENARIO === 'stampede-summary' || SCENARIO === 'stampede-wells') {
    const scenario = SCENARIO === 'stampede-summary' ? 'stampede_summary' : 'stampede_wells';
    const exec = SCENARIO === 'stampede-summary' ? 'stampedeSummary' : 'stampedeWells';
    return {
      scenarios: {
        [scenario]: {
          executor: 'per-vu-iterations',
          vus: 1,
          iterations: 1,
          maxDuration: '3m',
          exec,
          tags: { scenario: SCENARIO },
        },
      },
      thresholds: {
        checks: ['rate>0.99'],
      },
    };
  }

  if (SCENARIO === 'rag-search') {
    return {
      scenarios: {
        rag_search: {
          executor: 'constant-vus',
          vus: RAG_SEARCH_VUS,
          duration: `${RAG_SEARCH_DURATION_SECONDS}s`,
          exec: 'ragSearch',
          tags: { scenario: 'rag-search' },
        },
      },
      thresholds: {
        http_req_failed: ['rate<0.01'],
        checks: ['rate>0.99'],
        [`http_req_duration{endpoint:rag_search}`]: [`p(95)<${RAG_SEARCH_P95_MS}`],
      },
    };
  }

  if (SCENARIO === 'rag-burst') {
    return {
      scenarios: {
        rag_burst: {
          executor: 'per-vu-iterations',
          vus: 1,
          iterations: 1,
          maxDuration: '5m',
          exec: 'ragBurst',
          tags: { scenario: 'rag-burst' },
        },
      },
      thresholds: {
        // 15 of 25 requests must pass the fixed window and 10 must be rejected with 429.
        rate_limit_accepted: ['rate==0.6'],
        rate_limit_429: ['rate==0.4'],
        rate_limit_unexpected: ['rate==0'],
      },
    };
  }

  if (SCENARIO === 'chaos') {
    return {
      scenarios: {
        chaos: {
          executor: 'constant-vus',
          vus: 2,
          duration: `${CHAOS_DURATION_SECONDS}s`,
          exec: 'chaosProbe',
          tags: { scenario: 'chaos' },
        },
      },
      thresholds: {
        checks: ['rate>0.99'],
      },
    };
  }

  return {
    scenarios: {
      read_mix: {
        executor: 'ramping-vus',
        startVUs: 0,
        stages: [
          { duration: '15s', target: READ_START_VUS },
          { duration: `${READ_RAMP_SECONDS}s`, target: READ_VUS },
          { duration: `${READ_HOLD_SECONDS}s`, target: READ_VUS },
          { duration: '15s', target: 0 },
        ],
        gracefulRampDown: '15s',
        exec: 'readMix',
        tags: { scenario: 'read' },
      },
    },
    thresholds: {
      http_req_failed: ['rate<0.01'],
      checks: ['rate>0.99'],
      [`http_req_duration{endpoint:wells}`]: [`p(95)<${READ_P95_WELLS_MS}`],
      [`http_req_duration{endpoint:trajectory}`]: [`p(95)<${READ_P95_TRAJECTORY_MS}`],
      [`http_req_duration{endpoint:production}`]: [`p(95)<${READ_P95_PRODUCTION_MS}`],
      [`http_req_duration{endpoint:summary}`]: [`p(95)<${READ_P95_ANALYTICS_MS}`],
      [`http_req_duration{endpoint:monthly}`]: [`p(95)<${READ_P95_ANALYTICS_MS}`],
      [`http_req_duration{endpoint:report}`]: [`p(95)<${READ_P95_REPORT_MS}`],
    },
  };
}

export const options = scenarioOptions();

function getJson(response) {
  try {
    return response.json();
  } catch (_error) {
    return null;
  }
}

function requestOptions(endpoint, extraTags = {}, timeout = '30s') {
  return {
    tags: { endpoint, ...extraTags },
    timeout,
  };
}

function isOk(response) {
  return check(response, { 'HTTP 200': (r) => r.status === 200 });
}

export function setup() {
  if (SCENARIO !== 'forecast') {
    return {};
  }

  const response = http.get(`${BASE_URL}/api/wells`, { tags: { endpoint: 'setup' }, timeout: '30s' });
  if (response.status !== 200) {
    throw new Error(`GET /api/wells failed: HTTP ${response.status}. Is BASE_URL=${BASE_URL} reachable?`);
  }

  const wells = response.json();
  const producerWellIds = wells
    .filter((well) => String(well.type || '').toUpperCase() === 'OP')
    .map((well) => well.wellId);
  const nonProducerWellIds = wells
    .filter((well) => String(well.type || '').toUpperCase() !== 'OP')
    .map((well) => well.wellId);

  if (producerWellIds.length === 0) {
    throw new Error('No producer wells (type=OP) found in GET /api/wells.');
  }

  // On a clean Volve import wellId=3 is 15/9-F-4 (WI), not a producer.
  // The script uses discovered producer IDs for ONNX load and keeps WI as a negative control.
  console.log(JSON.stringify({
    event: 'forecast_wells',
    producerWellIds,
    nonProducerWellIds,
  }));

  return { producerWellIds, nonProducerWellIds };
}

// Stage 1: OLTP + OLAP + ClosedXML reads.
// Weights: wells 15%, trajectory 15%, production 20%, summary 15%, monthly 25%, reports 10%.
export function readMix() {
  const selector = (__ITER * 37 + __VU * 17) % 100;
  let response;
  let endpoint;

  if (selector < 15) {
    endpoint = 'wells';
    response = http.get(`${BASE_URL}/api/wells`, requestOptions(endpoint));
  } else if (selector < 30) {
    endpoint = 'trajectory';
    response = http.get(`${BASE_URL}/api/wells/${WELL_CODE}/trajectory`, requestOptions(endpoint));
  } else if (selector < 50) {
    endpoint = 'production';
    response = http.get(
      `${BASE_URL}/api/wells/${WELL_CODE}/production?page=1&pageSize=100`,
      requestOptions(endpoint),
    );
  } else if (selector < 65) {
    endpoint = 'summary';
    response = http.get(`${BASE_URL}/api/Analytics/summary`, requestOptions(endpoint));
  } else if (selector < 90) {
    endpoint = 'monthly';
    response = http.get(
      `${BASE_URL}/api/Analytics/monthly?wellCode=${WELL_CODE}`,
      requestOptions(endpoint),
    );
  } else {
    endpoint = 'report';
    response = http.get(`${BASE_URL}/api/Reports/monthly.xlsx`, requestOptions(endpoint));
  }

  isOk(response);

  if (endpoint === 'report') {
    reportBytes.add(response.body ? response.body.length : 0);
  }

  sleep(0.1 + Math.random() * 0.2);
}

// Stage 2: Hybrid forecast load.
// On the current dataset mode=retro invokes ONNX; mode=current with no cutoff is stopped and
// returns zeros without ML. Explicit cutoffDate=2015-06 exercises current-mode ML as well.
export function forecastMix(data) {
  const producerWellIds = data.producerWellIds;
  const nonProducerWellIds = data.nonProducerWellIds || [];
  const seed = __ITER + __VU * 31;

  if (
    FORECAST_NEGATIVE_EVERY > 0 &&
    nonProducerWellIds.length > 0 &&
    seed % FORECAST_NEGATIVE_EVERY === 0
  ) {
    const injectorId = nonProducerWellIds[seed % nonProducerWellIds.length];
    const url = `${BASE_URL}/api/forecast?wellId=${injectorId}&mode=retro`;
    const response = http.get(url, requestOptions('forecast-negative', { wellId: injectorId }));
    const body = getJson(response);

    check(response, {
      'HTTP 200': (r) => r.status === 200,
      'WI returns empty forecast': () => body !== null && Array.isArray(body.forecast) && body.forecast.length === 0,
    });
    return;
  }

  const wellId = producerWellIds[seed % producerWellIds.length];
  const window = FORECAST_WINDOWS[seed % FORECAST_WINDOWS.length];
  const variant = seed % 8;
  let query;
  let expectedMode;

  switch (variant) {
    case 0:
      expectedMode = 'retro';
      query = `wellId=${wellId}&mode=retro`;
      break;
    case 1:
      expectedMode = 'current';
      query = `wellId=${wellId}&mode=current`;
      break;
    case 2:
      expectedMode = 'retro';
      query = `wellId=${wellId}&mode=retro&arpsStart=${window.arpsStart}&arpsEnd=${window.arpsEnd}` +
        `&worStart=${window.worStart}&worEnd=${window.worEnd}`;
      break;
    case 3:
      expectedMode = 'retro';
      query = 'mode=retro';
      break;
    case 4:
      expectedMode = 'current';
      query = 'mode=current';
      break;
    case 5:
      expectedMode = 'retro';
      query = `mode=retro&arpsStart=${window.arpsStart}&arpsEnd=${window.arpsEnd}` +
        `&worStart=${window.worStart}&worEnd=${window.worEnd}`;
      break;
    case 6:
      expectedMode = 'current';
      query = `wellId=${wellId}&mode=current&cutoffDate=2015-06`;
      break;
    default:
      expectedMode = 'current';
      query = 'mode=current&cutoffDate=2015-06';
      break;
  }

  const response = http.get(`${BASE_URL}/api/forecast?${query}`, requestOptions('forecast', { wellId }));
  const body = getJson(response);

  check(response, {
    'HTTP 200': (r) => r.status === 200,
    'mode matches': () => body !== null && body.mode === expectedMode,
    'forecast has 6 points': () => body !== null && Array.isArray(body.forecast) && body.forecast.length === 6,
  });
}

export function stampedeSummary() {
  sleep(CACHE_COOLDOWN_SECONDS);

  const requests = Array.from({ length: 50 }, () => ({
    method: 'GET',
    url: `${BASE_URL}/api/Analytics/summary`,
    params: {
      tags: { endpoint: 'cache_summary' },
      timeout: '30s',
    },
  }));

  const responses = http.batch(requests);
  const statuses = {};
  for (const response of responses) {
    statuses[response.status] = (statuses[response.status] || 0) + 1;
    check(response, { 'HTTP 200': (r) => r.status === 200 });
  }

  console.log(JSON.stringify({ event: 'cache_probe', kind: 'summary', requests: 50, statuses }));
  sleep(10);
}

export function stampedeWells() {
  sleep(CACHE_COOLDOWN_SECONDS);

  const requests = WELL_CODES.map((code) => ({
    method: 'GET',
    url: `${BASE_URL}/api/Analytics/monthly?wellCode=${code}`,
    params: {
      tags: { endpoint: 'cache_monthly' },
      timeout: '30s',
    },
  }));

  const responses = http.batch(requests);
  const statuses = {};
  for (const response of responses) {
    statuses[response.status] = (statuses[response.status] || 0) + 1;
    check(response, { 'HTTP 200': (r) => r.status === 200 });
  }

  console.log(JSON.stringify({ event: 'cache_probe', kind: 'wells', requests: responses.length, statuses }));
  sleep(10);
}

export function ragSearch() {
  const question = RAG_SEARCH_QUESTIONS[(__ITER + __VU) % RAG_SEARCH_QUESTIONS.length];
  const response = http.get(
    `${BASE_URL}/api/documents/search?q=${encodeURIComponent(question)}&field=VOLVE&top=5`,
    requestOptions('rag_search'),
  );
  const body = getJson(response);

  check(response, {
    'HTTP 200': (r) => r.status === 200,
    'search returns sources': () => body !== null && Array.isArray(body) && body.length > 0,
  });

  sleep(0.1);
}

// Stage 4: rate-limit burst.
//
// dry (default): question is 1501 characters, so the 15 requests that pass the limiter are
// rejected by the controller (HTTP 400) before any search/LLM call. The 10 remaining requests
// get HTTP 429. No LLM tokens are consumed.
//
// valid: the 15 accepted requests are real /ask calls and do consume tokens. Use only on a
// staging stand or with a cheap question; local 15 concurrent 8B generations can be expensive.
export function ragBurst() {
  if (RAG_BURST_COOLDOWN_SECONDS > 0) {
    sleep(RAG_BURST_COOLDOWN_SECONDS);
  }

  const valid = RAG_BURST_MODE === 'valid';
  const question = valid ? RAG_BURST_QUESTION : 'x'.repeat(1501);
  const acceptedStatus = valid ? 200 : 400;
  const body = JSON.stringify({ question });
  const headers = { 'Content-Type': 'application/json' };
  if (RATE_LIMIT_IP) {
    headers['X-Forwarded-For'] = RATE_LIMIT_IP;
  }

  const requests = Array.from({ length: 25 }, () => ({
    method: 'POST',
    url: `${BASE_URL}/api/documents/ask`,
    body,
    params: {
      headers,
      tags: { endpoint: 'ask_burst' },
      timeout: '180s',
    },
  }));

  const responses = http.batch(requests);
  const statuses = {};
  let accepted = 0;
  let limited = 0;
  let unexpected = 0;

  for (const response of responses) {
    statuses[response.status] = (statuses[response.status] || 0) + 1;
    const isAccepted = response.status === acceptedStatus;
    const isLimited = response.status === 429;
    rateLimitAccepted.add(isAccepted);
    rateLimit429.add(isLimited);
    rateLimitUnexpected.add(!isAccepted && !isLimited);

    if (isAccepted) {
      accepted++;
    } else if (isLimited) {
      limited++;
    } else {
      unexpected++;
    }

    check(response, { 'expected accepted or 429': (r) => r.status === acceptedStatus || r.status === 429 });
  }

  console.log(JSON.stringify({
    event: 'rag_burst',
    mode: RAG_BURST_MODE,
    acceptedStatus,
    requests: responses.length,
    accepted,
    limited,
    unexpected,
    statuses,
  }));
}

// Stage 5: run this while ClickHouse is stopped.
// /health and PostgreSQL-backed endpoints must stay 200; /api/Analytics/summary may return 200
// or RFC 7807 500, but must not return an HTML error page or take the process down.
export function chaosProbe() {
  const health = http.get(`${BASE_URL}/health`, requestOptions('chaos_health', {}, '5s'));
  check(health, { 'health 200': (r) => r.status === 200 });

  const wells = http.get(`${BASE_URL}/api/wells`, requestOptions('chaos_wells'));
  check(wells, { 'wells 200': (r) => r.status === 200 });

  const trajectory = http.get(
    `${BASE_URL}/api/wells/${WELL_CODE}/trajectory`,
    requestOptions('chaos_trajectory'),
  );
  check(trajectory, { 'trajectory 200': (r) => r.status === 200 });

  const analytics = http.get(
    `${BASE_URL}/api/Analytics/summary`,
    requestOptions('chaos_analytics', {}, '15s'),
  );
  const contentType = analytics.headers['Content-Type'] || analytics.headers['content-type'] || '';
  const problemContentType = String(contentType).toLowerCase().includes('application/problem+json');
  const problemBody = getJson(analytics);
  const isProblemDetails = problemContentType && problemBody !== null &&
    (typeof problemBody.title === 'string' || typeof problemBody.type === 'string');

  if (analytics.status === 200) {
    chaosAnalytics200.add(1);
  } else if (analytics.status === 500 && isProblemDetails) {
    chaosAnalytics500.add(1);
  } else {
    chaosAnalyticsUnexpected.add(1);
  }

  check(analytics, {
    'analytics is 200 or RFC 7807 500': (r) =>
      r.status === 200 || (r.status === 500 && isProblemDetails),
  });

  sleep(1);
}
