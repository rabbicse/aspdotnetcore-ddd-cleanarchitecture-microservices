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
  where to connect (`REALTIME_PUBLIC_URL`) and, signed in, hands it the short-lived access token, which it sends as the
  subprotocol `access_token.<jwt>` (browsers cannot set headers on a WebSocket). That is the one place a token reaches
  browser JavaScript; the refresh token stays in its httpOnly cookie. Reconnects back off from 1 s to 30 s.
- **Documents** go straight from the browser to object storage with KYC's presigned URL: declare the file, `PUT` it
  with the returned headers, then confirm ([`components/document-upload.tsx`](components/document-upload.tsx)).
- **Errors** are RFC 9457 problem details from the services; the UI shows `title`, `detail` and validation `errors`.

## How it talks to the backend

```text
browser ──/backend/kyc/*──────► Next.js route handler ──► KYC_API_URL     (KYC API)
        ──/backend/wallet/*───►  (app/backend/…)      ──► WALLET_API_URL  (Wallet API)
        ──/backend/sandbox/*──►                        ──► SANDBOX_URL     (message sandbox)
        ──/api/session/*──────► sign in / out          ──► CHABI_URL       (Chabi, AUTH_MODE=chabi)
```

The browser only calls its own origin, so the services need no CORS. The proxy forwards a short allow-list of headers
(`Content-Type`, `Accept`, `Idempotency-Key`, `If-Match`) and passes back `Location`, `Idempotency-Replayed`,
`Retry-After` and `ETag`.

### Sign-in

- **`AUTH_MODE=none`** (default; the compose stack runs its APIs with auth off). No sign-in. Customers you register
  are remembered in `localStorage` as "demo customers"; the header's **Acting as** picker switches between them, and
  the operator page can adopt any existing customer. Register two to try a transfer.
- **`AUTH_MODE=chabi`**. Users register and sign in with email and password through Chabi's public application
  `wallet-app` (client id, no secret; [docs/identity.md](../../docs/identity.md)). The route handlers keep the access
  token and Chabi's rotating refresh token in **httpOnly cookies**; browser JavaScript never sees a token. The proxy
  adds `Authorization: Bearer …` to KYC and Wallet calls and refreshes the access token shortly before it expires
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
devops/scripts/up.sh all       # KYC API on :8080; add the wallet, screening, notification overlays as they land
```

Or run the client in compose too, with the `web` overlay: `http://localhost:13080`.

```bash
docker compose --env-file devops/.env -f devops/compose/compose.yml -f devops/compose/compose.postgres.yml \
  -f devops/compose/compose.web.yml up --build -d web
```

### Environment variables

Read when a request arrives, so one build (and one image) runs anywhere.

| Variable | Default | Meaning |
|---|---|---|
| `KYC_API_URL` | `http://localhost:8080` | KYC API (compose: `http://api:8080`) |
| `WALLET_API_URL` | `http://localhost:18081` | Wallet API (compose: `http://wallet-api:8080`) |
| `SANDBOX_URL` | `http://localhost:18099` | Message sandbox (compose: `http://message-sandbox:8080`) |
| `AUTH_MODE` | value of `NEXT_PUBLIC_AUTH_MODE`, else `none` | `none` or `chabi` |
| `NEXT_PUBLIC_AUTH_MODE` | `none` | Build-time default for the auth mode (Docker build arg) |
| `CHABI_URL` | `http://localhost:18080` | Chabi, as this server reaches it (compose: `http://chabi:8080`) |
| `CHABI_CLIENT_ID` | (none) | `wallet-app`'s client id, printed by `identity-init`; required with `AUTH_MODE=chabi` |
| `REALTIME_PUBLIC_URL` | `ws://localhost:18086/ws` | Where the **browser** opens the live-updates WebSocket (Realtime, or a gateway path such as `/realtime/ws`); empty turns live updates off |

Compose maps them from `devops/.env`: `WEB_PORT` (13080), `WEB_AUTH_MODE`, `WALLET_APP_CLIENT_ID`, and
`WEB_KYC_API_URL` / `WEB_WALLET_API_URL` / `WEB_SANDBOX_URL` to point elsewhere.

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

CI: [`.github/workflows/web-ci.yml`](../../.github/workflows/web-ci.yml) runs all four, then builds the image.

## Layout

```text
app/                       pages (server components that render one client screen each)
  backend/[service]/…      the proxy to KYC, Wallet and the sandbox
  api/session/…            sign in, register, sign out, who am I (Chabi mode)
components/                screens and UI building blocks (ui.tsx)
lib/api/                   typed clients: http.ts (problem details), kyc.ts, wallet.ts, sandbox.ts
lib/client/                identity (who am I acting as), polling, localStorage
lib/server/                config, proxy helpers, Chabi calls, session cookies (server only)
lib/money.ts, lib/idempotency.ts
```
