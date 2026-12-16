// k6 load test for the KYC API.
//
// From the repository root (the stack and k6 are defined in devops/compose; see devops/README.md):
//   devops/scripts/up.sh all                                                         # start the stack
//   devops/scripts/up.sh all loadtest -- --profile loadtest run --rm k6              # smoke (default)
//   K6_SCENARIO=load   devops/scripts/up.sh all loadtest -- --profile loadtest run --rm k6   # sustained load
//   K6_SCENARIO=stress devops/scripts/up.sh all loadtest -- --profile loadtest run --rm k6   # breaking point
//
// Or with a local k6 install:
//   k6 run -e BASE_URL=http://localhost:8080 -e SCENARIO=load tests/load/k6/customers.js
//
// What one iteration does (a realistic read-heavy mix):
//   1. POST /api/customers            register a customer          (write path: PostgreSQL + outbox -> relay -> Kafka)
//   2. GET  /api/customers/{id}       wait until the read model has it (KYC.Worker projects it to Mongo), then
//                                     read it back 3 times          (read path: DistCache -> Mongo)
//   3. GET  /api/customers?page=1&pageSize=20   first page of the list, on ~10% of iterations   (read path: DistCache -> Mongo)
//
// Reads are eventually consistent (ADR 0005): a new customer is a 404 until the projection catches up. Step 2 polls
// for it (tag await_projection; a 404 there is expected, not a failed request) and records the wait as
// projection_lag_ms, so the lag is measured instead of being counted as errors.

import http from 'k6/http';
import { check, group, sleep } from 'k6';
import { Counter, Trend } from 'k6/metrics';

const BASE_URL = __ENV.BASE_URL || 'http://localhost:8080';
const SCENARIO = __ENV.SCENARIO || 'smoke';
// How long a new customer may take to reach the read model before the iteration counts it as missing.
const PROJECTION_TIMEOUT_MS = Number(__ENV.PROJECTION_TIMEOUT_MS || 10000);

const customersCreated = new Counter('customers_created');
const projectionLag = new Trend('projection_lag_ms', true);
const notYetProjected = http.expectedStatuses(200, 404);

const scenarios = {
  // Does it work at all? 1 user for 30 seconds. Run this on every build.
  smoke: {
    executor: 'constant-vus',
    vus: 1,
    duration: '30s',
  },
  // Typical sustained traffic: ramp to 20 users, hold, ramp down.
  load: {
    executor: 'ramping-vus',
    startVUs: 0,
    stages: [
      { duration: '1m', target: 20 },
      { duration: '3m', target: 20 },
      { duration: '30s', target: 0 },
    ],
    gracefulRampDown: '15s',
  },
  // Beyond expected traffic: keep climbing until something gives.
  stress: {
    executor: 'ramping-vus',
    startVUs: 0,
    stages: [
      { duration: '1m', target: 50 },
      { duration: '2m', target: 100 },
      { duration: '2m', target: 200 },
      { duration: '1m', target: 0 },
    ],
    gracefulRampDown: '30s',
  },
  // A sudden burst of traffic, then recovery.
  spike: {
    executor: 'ramping-vus',
    startVUs: 0,
    stages: [
      { duration: '30s', target: 10 },
      { duration: '10s', target: 150 },
      { duration: '1m', target: 150 },
      { duration: '10s', target: 10 },
      { duration: '1m', target: 10 },
    ],
  },
};

if (!scenarios[SCENARIO]) {
  throw new Error(`Unknown SCENARIO "${SCENARIO}". Use one of: ${Object.keys(scenarios).join(', ')}`);
}

export const options = {
  scenarios: { [SCENARIO]: scenarios[SCENARIO] },
  thresholds: {
    // The run FAILS (non-zero exit) if any of these are not met.
    http_req_failed: ['rate<0.01'],                       // under 1% errors
    'http_req_duration{name:create}': ['p(95)<800'],      // writes: p95 under 800 ms
    'http_req_duration{name:get_by_id}': ['p(95)<300'],   // cached reads: p95 under 300 ms
    'http_req_duration{name:list}': ['p(95)<500'],        // one page of the list: p95 under 500 ms
    projection_lag_ms: ['p(95)<5000'],                    // write -> readable: p95 under 5 s (relay + Kafka + projection)
    checks: ['rate>0.99'],
  },
};

const JSON_HEADERS = { headers: { 'Content-Type': 'application/json' } };

function newCustomer() {
  const unique = `${__VU}-${__ITER}-${Date.now()}`;
  return JSON.stringify({
    firstName: 'Load',
    lastName: `Test-${unique}`,
    dob: '1990-05-17',
    customerAddress: {
      street: '12 St James Square',
      city: 'London',
      country: 'United Kingdom',
      zipCode: 'SW1Y 4JH',
    },
  });
}

export function setup() {
  // Fail fast with a clear message instead of thousands of connection errors.
  const ready = http.get(`${BASE_URL}/health/ready`);
  if (ready.status !== 200) {
    throw new Error(`The API at ${BASE_URL} is not ready (GET /health/ready returned ${ready.status}).`);
  }
}

export default function () {
  let customerId;

  group('register', () => {
    const response = http.post(`${BASE_URL}/api/customers`, newCustomer(), {
      ...JSON_HEADERS,
      tags: { name: 'create' },
    });

    const created = check(response, {
      'create: status is 201': (r) => r.status === 201,
      'create: returns an id': (r) => r.status === 201 && !!r.json('id'),
    });

    if (created) {
      customersCreated.add(1);
      customerId = response.json('id');
    }
  });

  if (customerId) {
    group('await projection', () => {
      const url = `${BASE_URL}/api/customers/${customerId}`;
      const started = Date.now();
      let status = 0;
      while (Date.now() - started < PROJECTION_TIMEOUT_MS) {
        status = http.get(url, { tags: { name: 'await_projection' }, responseCallback: notYetProjected }).status;
        if (status !== 404) break;
        sleep(0.1);
      }
      projectionLag.add(Date.now() - started);
      if (!check(status, { 'projection: customer is readable': (s) => s === 200 })) customerId = undefined;
    });
  }

  if (customerId) {
    group('read back', () => {
      for (let i = 0; i < 3; i++) {
        const response = http.get(`${BASE_URL}/api/customers/${customerId}`, {
          tags: { name: 'get_by_id' },
        });
        check(response, {
          'get: status is 200': (r) => r.status === 200,
          'get: returns the same id': (r) => r.status === 200 && r.json('id') === customerId,
        });
        sleep(0.2);
      }
    });
  }

  if (Math.random() < 0.1) {
    group('list', () => {
      // Paged (pageSize 1..100, default 20), so a list call costs the same however many customers exist.
      const response = http.get(`${BASE_URL}/api/customers?page=1&pageSize=20`, { tags: { name: 'list' } });
      check(response, {
        'list: status is 200': (r) => r.status === 200,
        'list: is one page of at most 20': (r) =>
          r.status === 200 && r.json('page') === 1 && r.json('pageSize') === 20 && r.json('items').length <= 20,
      });
    });
  }

  sleep(1);
}
