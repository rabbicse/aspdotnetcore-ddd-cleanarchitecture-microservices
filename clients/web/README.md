# Taka Wallet: web client

The browser front end of the [digital-wallet showcase](../../docs/wallet/README.md). It drives the six core cases
end to end against the real services: register with KYC, get screened and verified, watch the wallet open, top up,
send money to another customer, withdraw to a bank, and read the notifications that come out the other end.

Next.js (App Router, TypeScript strict), React 19 and Tailwind CSS. No UI kit, no state library, no data-fetching
library: the whole client is a few small modules you can read in one sitting.

## Pages

| Page | What it does | Backend |
|---|---|---|
| `/` Overview | Where the customer is in the journey: registered → screened → verified → wallet open | KYC, Wallet |
| `/onboarding` | Register (`POST /api/customers`), then poll the KYC status until Screening (or an operator) decides. Optional document upload | KYC, MinIO |
| `/wallet` | Balance, available balance (balance minus holds), ledger. Top up, send, withdraw; follow each transfer and withdrawal until its saga ends | Wallet |
| `/notifications` | The customer's emails from the message sandbox (`customer-{id}@wallet.example`) | Message sandbox |
| `/operator` | Demo back office: every customer, paged, with KYC's manual verify and reject (handy when Screening is not running) | KYC |
| `/sign-in` | Chabi sign-in and registration (only with `AUTH_MODE=chabi`) | Chabi |

### Things worth looking at

- **Idempotency keys** ([`lib/idempotency.ts`](lib/idempotency.ts)). Every top-up, transfer and withdrawal carries an
  `Idempotency-Key`: a fresh `crypto.randomUUID()` per attempt. If the outcome is unknown (network error, timeout,
  5xx), the key is kept and submitting again re-sends it, so the server replays its first answer instead of moving
  the money twice. A definite answer (2xx, 4xx) or a changed request starts a new attempt. A replayed top-up
  (`Idempotency-Replayed: true`) is shown as "Already applied".
- **Money** ([`lib/money.ts`](lib/money.ts)). The API speaks integer poisha (minor units, BDT). The UI shows
  `৳1,234.50` and reads amounts typed in taka, without floating point (`0.29` is 29 poisha, not 28).
- **Eventual consistency.** Reads lag writes (outbox → Kafka → projection), so the pages poll
  ([`lib/client/use-poll.ts`](lib/client/use-poll.ts)) until the thing they wait for appears: the new customer, the
  KYC decision, the wallet, the end of a saga.
- **Live updates** ([`lib/client/use-realtime.ts`](lib/client/use-realtime.ts)). The wallet screen opens a WebSocket to
  the [Realtime](../../microservices/Realtime/README.md) service and re-reads balance and ledger when a push about the
  wallet arrives (and after every reconnect); while connected it polls every 60 s instead of 5 s. Route handlers
  cannot upgrade a connection, so the socket does not go through `/backend`: `GET /api/realtime` tells the browser
  where to connect (`REALTIME_PUBLIC_URL`, by default the gateway's `ws://localhost:18090/realtime/ws`) and, signed in, hands it the short-lived access token, which it sends as the
  subprotocol `access_token.<jwt>` (browsers cannot set headers on a WebSocket). That is the one place a token reaches
  browser JavaScript; the refresh token stays in its httpOnly cookie. Reconnects back off from 1 s to 30 s.
- **Documents** go straight from the browser to object storage with KYC's presigned URL: declare the file, `PUT` it
  with the returned headers, then confirm ([`components/document-upload.tsx`](components/document-upload.tsx)).
- **Errors** are RFC 9457 problem details from the services; the UI shows `title`, `detail` and validation `errors`.

## How it talks to the backend

```text
browser ──/backend/kyc/*──────► Next.js route handler ──► GATEWAY_URL/kyc/*     ──► KYC API
        ──/backend/wallet/*───►  (app/backend/…)      ──► GATEWAY_URL/wallet/*  ──► Wallet API
        ──/backend/sandbox/*──►                        ──► SANDBOX_URL           (message sandbox, direct)
        ──/api/session/*──────► sign in / out          ──► CHABI_URL             (Chabi, AUTH_MODE=chabi)
        ──WebSocket────────────────────────────────────► REALTIME_PUBLIC_URL     (gateway /realtime/ws ──► Realtime)
```

All API traffic goes through the [API gateway](../../microservices/Gateway/README.md) (YARP): the proxy prefixes the
path with the service's gateway route (`/backend/wallet/api/wallets/me` → `{GATEWAY_URL}/wallet/api/wallets/me`), and
the gateway strips it again before the service. `KYC_API_URL` or `WALLET_API_URL`, when set, send that service's calls
straight to it instead (a service run on its own). The message sandbox is a dev tool, not a platform service, and the
gateway has no route for it, so `/backend/sandbox` stays direct.

The browser only calls its own origin, so neither the gateway nor the services need CORS for it. The proxy forwards a
short allow-list of headers (`Content-Type`, `Accept`, `Idempotency-Key`, `If-Match`, `X-Correlation-Id`) and passes
back `Location`, `Idempotency-Replayed`, `Retry-After`, `ETag` and the gateway's `X-Correlation-Id`. A `Location` on
the upstream (the gateway answers `/wallet/api/transfers/9`, a service reached directly `/api/transfers/9`) comes back
as this app's own path, `/backend/wallet/api/transfers/9`; Locations on other hosts are passed on as they are. A
service that is not running is the gateway's `502` problem, shown as "service could not be reached"; `429` from the
gateway's rate limit carries `Retry-After` and counts as retryable.

### Sign-in

- **`AUTH_MODE=none`** (default; the compose stack runs its APIs with auth off). No sign-in. Customers you register
  are remembered in `localStorage` as "demo customers"; the header's **Acting as** picker switches between them, and
  the operator page can adopt any existing customer. Register two to try a transfer.
- **`AUTH_MODE=chabi`**. Users register and sign in with email and password through Chabi's public application
  `wallet-app` (client id, no secret; [docs/identity.md](../../docs/identity.md)). The route handlers keep the access
  token and Chabi's rotating refresh token in **httpOnly cookies**; browser JavaScript never sees a token. The proxy
  adds `Authorization: Bearer …` to KYC and Wallet calls (the gateway forwards it unchanged, and checks it at the edge
  too with the `identity` overlay) and refreshes the access token shortly before it expires
  (`POST /api/v1/auth/refresh`, JSON, like the mobile app; concurrent requests share one refresh, since refresh tokens
  are single use, and the rotated token replaces the old one). A refused refresh token (`401`
  `invalid_refresh_token` or `refresh_token_reused`) signs the user out; when Chabi is only unreachable or failing,
  the cookies stay and the next request tries again. The customer record comes from
  `GET /api/customers/me`; until KYC has it, the id registered from this browser is remembered per user. The wallet
  comes from `GET /api/wallets/me` (the wallet whose owner is the token's `sub`; `404` until it opens). The operator
  page needs a user with Chabi's `operator` role.
- With `AUTH_MODE=none` there is no user, so both `/me` endpoints always answer `404`: the demo looks the wallet up
  by the picked customer instead (`GET /api/wallets?customerId=`). Either way, `404` means "no wallet yet".

## Run it

Requires Node.js 22 or later (CI uses 24).

```bash
cd clients/web
npm ci
cp .env.example .env.local     # optional: the defaults match the local compose stack
npm run dev                    # http://localhost:3000
```

Bring the backend up first (from the repository root; see [devops/README.md](../../devops/README.md)):

```bash
devops/scripts/up.sh all       # everything, the gateway on :18090 included
```

The dev server reaches the stack through the gateway on `http://localhost:18090` (overlay `gateway`, in `all`). Or
run the client in compose too, with the `web` overlay (`http://localhost:13080`); the helper scripts add the `gateway`
overlay with it, since the web service depends on the gateway:

```bash
devops/scripts/up.sh postgres wallet web       # + gateway
```

### Environment variables

Read when a request arrives, so one build (and one image) runs anywhere.

| Variable | Default | Meaning |
|---|---|---|
| `GATEWAY_URL` | `http://localhost:18090` | The API gateway as this server reaches it (compose: `http://gateway:8080`); KYC on `/kyc`, Wallet on `/wallet` |
| `KYC_API_URL` | (unset) | Optional: KYC API directly, bypassing the gateway (e.g. `http://localhost:8080`) |
| `WALLET_API_URL` | (unset) | Optional: Wallet API directly, bypassing the gateway (e.g. `http://localhost:18081`) |
| `SANDBOX_URL` | `http://localhost:18099` | Message sandbox, always direct (compose: `http://message-sandbox:8080`) |
| `AUTH_MODE` | value of `NEXT_PUBLIC_AUTH_MODE`, else `none` | `none` or `chabi` |
| `NEXT_PUBLIC_AUTH_MODE` | `none` | Build-time default for the auth mode (Docker build arg) |
| `CHABI_URL` | `http://localhost:18080` | Chabi, as this server reaches it (compose: `http://chabi:8080`) |
| `CHABI_CLIENT_ID` | (none) | `wallet-app`'s client id, printed by `identity-init`; required with `AUTH_MODE=chabi` |
| `REALTIME_PUBLIC_URL` | `ws://localhost:18090/realtime/ws` | Where the **browser** opens the live-updates WebSocket: the gateway's route to Realtime (an absolute URL such as `ws://localhost:18086/ws` reaches Realtime directly; a path is resolved against the page); empty turns live updates off |

Compose maps them from `devops/.env`: `WEB_PORT` (13080), `WEB_AUTH_MODE`, `WALLET_APP_CLIENT_ID`, `WEB_REALTIME_URL`,
and `WEB_GATEWAY_URL` / `WEB_KYC_API_URL` / `WEB_WALLET_API_URL` / `WEB_SANDBOX_URL` to point elsewhere.

### Demo inputs

- **Sanctions:** Screening flags the fictional names on its seeded list. Register with one to see KYC reject the
  customer; send money to such a customer to see the transfer rejected.
- **Transfer limit:** above ৳50,000.00 a transfer is flagged and the hold released.
- **Bank references:** `FAIL-…` is always declined (the hold is released); `FLAKY-…` fails a few times, then succeeds.

## Scripts

| Command | Does |
|---|---|
| `npm run dev` | Development server on port 3000 |
| `npm run lint` | ESLint (Next.js core web vitals + TypeScript rules), no warnings allowed |
| `npm run typecheck` | Generates route types, then `tsc --noEmit` |
| `npm test` | Vitest: API client, money, idempotency, proxy and token helpers |
| `npm run build` | Production build (standalone output) |

| `npm run test:e2e` | Playwright browser tests against a running stack (below); skipped unless `E2E_WEB_URL` is set |

CI: [`.github/workflows/web-ci.yml`](../../.github/workflows/web-ci.yml) runs the first four, then builds the image.

## Browser end-to-end tests (Playwright)

[`e2e/`](e2e) drives this UI in Chromium through the six core wallet cases on the full compose stack, the way the
cross-service [Storyline tests](../../tests/Storyline.EndToEndTests) drive the APIs: the web app (`:13080`) reaches every
service through the gateway, and the tests only click, type and read the pages (accessible locators: roles, labels,
text).

| Spec | Case |
|---|---|
| `onboarding.spec.ts` | 1: register on `/onboarding`, Verified, the wallet open on `/` and `/wallet`, the welcome email on `/notifications`. 2: "Ivan Sanctioned" (Screening's fictional sanctions list) is Rejected, no wallet, the rejection email |
| `top-up.spec.ts` | 3: the first answer of a top-up is lost on the way back (the test aborts the response after Wallet got the request); "The outcome is unknown", submit again, "Already applied", one credit in the balance and the ledger |
| `transfers.spec.ts` | 4: two customers in two browser contexts; a transfer by customer id is cleared, both balances and ledgers move, "You sent" / "You received" emails. 5: over ৳50,000.00 the transfer is Rejected (`amount-over-limit`) and the hold released |
| `withdrawals.spec.ts` | 6: an `OK-` bank reference is paid out, a `FAIL-` one fails and its hold is released; balances, ledger and emails |
| `smoke.spec.ts` | Every page loads for a new visitor without console errors; the wallet screen's WebSocket to Realtime connects and gets its `hello` |

Every run registers new customers (names unique to the run), so the suite can run again and again on a long-lived
stack. The tests wait with `expect(...).toPass()` and the Storyline budgets (onboarding 120 s, sagas 60 s, payouts
240 s, emails 90 s), never fixed sleeps for an outcome. Run it against a stack **without** the `identity` overlay
(`AUTH_MODE=none`): the tests play customers through the header's demo-customer picker, not Chabi.

```bash
# from the repository root: the stack, with the web app, the gateway and Realtime
cp devops/.env.example devops/.env
devops/scripts/up.sh postgres search wallet screening payout partners notification accounting web realtime gateway \
  -- up --build --detach --wait            # or: devops/scripts/up.sh all

cd clients/web
npm ci
npx playwright install chromium            # once; add --with-deps on a fresh Linux machine
E2E_WEB_URL=http://localhost:13080 npm run test:e2e
E2E_WEB_URL=http://localhost:13080 npx playwright test e2e/transfers.spec.ts --headed   # one spec, watching
```

`E2E_WEB_URL` is the web app's address; unset, every test is skipped (so `npm run test:e2e` is harmless without a
stack). The dev server works too (`npm run dev`, then `E2E_WEB_URL=http://localhost:3000`). Chromium only; two
workers, since the stack is shared; one retry on CI.

**Debugging.** A failed test keeps its trace, screenshot and video in `test-results/`, and the HTML report in
`playwright-report/`: `npx playwright show-report` opens the report, and
`npx playwright show-trace test-results/<test>/trace.zip` the trace viewer (every action, DOM snapshots, console,
network). `npx playwright test --ui` runs the tests interactively, `--debug` steps through one with the inspector.
In CI, [`.github/workflows/web-e2e.yml`](../../.github/workflows/web-e2e.yml) starts the stack, runs the suite and,
on failure, uploads the report, the traces and the compose logs as the `web-e2e-results` artifact.

## Layout

```text
app/                       pages (server components that render one client screen each)
  backend/[service]/…      the proxy: KYC and Wallet through the gateway, the sandbox directly
  api/session/…            sign in, register, sign out, who am I (Chabi mode)
components/                screens and UI building blocks (ui.tsx)
lib/api/                   typed clients: http.ts (problem details), kyc.ts, wallet.ts, sandbox.ts
lib/client/                identity (who am I acting as), polling, localStorage
lib/server/                config, proxy helpers, Chabi calls, session cookies (server only)
lib/money.ts, lib/idempotency.ts
```
