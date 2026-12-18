# 6. Clients

Both clients drive the six core cases end to end against the real services: register with KYC, get screened and
verified, watch the wallet open, top up, send money, withdraw, and read the notifications. They share the same
client-side rules:

- **Idempotency keys** on every top-up, transfer and withdrawal: a fresh UUID per attempt; the key is kept and resent
  when the outcome is unknown (network error, timeout, `5xx`); a definite answer (`2xx`, `4xx`) or a changed request
  starts a new attempt. A replayed answer (`Idempotency-Replayed: true`) is shown as "already applied".
- **Money in integer poisha**: amounts are typed in taka, shown as `৳1,234.50`, never handled as floating point.
- **Eventual consistency**: the clients poll until the thing they wait for appears (the customer, the KYC decision,
  the wallet, the end of a saga); a `404` right after a write means "not there yet".
- **Live updates**: both open a WebSocket to Realtime and re-read balance and ledger on a push and after every
  reconnect (backoff 1 s doubling to 30 s, with jitter); polling remains the fallback.

## 6.1 Web client (Next.js)

`clients/web`: Next.js (App Router, TypeScript strict), React 19 and Tailwind CSS; no UI kit, state library or
data-fetching library.

| Page | What it does | Backend |
|---|---|---|
| `/` Overview | Where the customer is in the journey: registered → screened → verified → wallet open | KYC, Wallet |
| `/onboarding` | Register, poll the KYC status until a decision; optional document upload | KYC, MinIO |
| `/wallet` | Balance, available balance, ledger; top up, send, withdraw; follow each saga to its end | Wallet |
| `/notifications` | The customer's emails from the message sandbox | Message sandbox |
| `/operator` | Demo back office: every customer, paged, with manual verify and reject | KYC |
| `/sign-in` | Chabi sign-in and registration (only with `AUTH_MODE=chabi`) | Chabi |

**How it talks to the backend.** The browser calls only its own origin; route handlers proxy to the API gateway, so
neither the gateway nor the services need CORS for it:

```text
browser ──/backend/kyc/*──────► Next.js route handler ──► GATEWAY_URL/kyc/*     ──► KYC API
        ──/backend/wallet/*───►  (app/backend/…)      ──► GATEWAY_URL/wallet/*  ──► Wallet API
        ──/backend/sandbox/*──►                        ──► SANDBOX_URL           (message sandbox, direct)
        ──/api/session/*──────► sign in / out          ──► CHABI_URL             (Chabi, AUTH_MODE=chabi)
        ──WebSocket────────────────────────────────────► REALTIME_PUBLIC_URL     (gateway /realtime/ws ──► Realtime)
```

The gateway strips the prefix again before the service and forwards `Authorization` and `Idempotency-Key` unchanged.
The message sandbox is a dev tool with no gateway route, so it stays direct; `KYC_API_URL` / `WALLET_API_URL` bypass
the gateway for one service. The proxy forwards an allow-list of request headers (`Content-Type`, `Accept`,
`Idempotency-Key`, `If-Match`, `X-Correlation-Id`) and passes back `Location`, `Idempotency-Replayed`, `Retry-After`,
`ETag` and `X-Correlation-Id`. A `Location` the gateway rewrote (`/wallet/api/transfers/9`) comes back as the app's own
`/backend/wallet/api/transfers/9`. The WebSocket cannot go through a route handler, so `GET /api/realtime` tells the
browser where to connect (`REALTIME_PUBLIC_URL`, the gateway's `/realtime/ws`) and, when signed in, hands it the
short-lived access token, which it sends as the subprotocol `access_token.<jwt>`.

**Sign-in modes.**

- `AUTH_MODE=none` (default; the compose APIs run with auth off): no sign-in. Registered customers are remembered in
  `localStorage` as demo customers; the header's **Acting as** picker switches between them. Register two to try a
  transfer. The wallet is looked up by customer (`GET /api/wallets?customerId=`).
- `AUTH_MODE=chabi`: users register and sign in through Chabi's public application `wallet-app`. Route handlers keep
  the access token and the rotating refresh token in **httpOnly cookies**; browser JavaScript sees a token only for
  the WebSocket. The proxy adds `Authorization: Bearer …` and refreshes shortly before expiry
  (`POST /api/v1/auth/refresh`; concurrent requests share one refresh). A refused refresh token signs the user out;
  an unreachable Chabi keeps the session. The customer comes from `GET /api/customers/me`, the wallet from
  `GET /api/wallets/me`. The operator page needs Chabi's `operator` role.

| Variable | Default | Meaning |
|---|---|---|
| `GATEWAY_URL` | `http://localhost:18090` | The API gateway (compose: `http://gateway:8080`); KYC on `/kyc`, Wallet on `/wallet` |
| `KYC_API_URL`, `WALLET_API_URL` | unset | Optional: one service directly, bypassing the gateway |
| `SANDBOX_URL` | `http://localhost:18099` | Message sandbox, always direct (compose: `http://message-sandbox:8080`) |
| `AUTH_MODE` | `NEXT_PUBLIC_AUTH_MODE`, else `none` | `none` or `chabi` |
| `CHABI_URL` | `http://localhost:18080` | Chabi as the server reaches it |
| `CHABI_CLIENT_ID` | none | `wallet-app`'s client id; required with `chabi` |
| `REALTIME_PUBLIC_URL` | `ws://localhost:18090/realtime/ws` | Where the browser opens the live-updates socket (the gateway's route to Realtime); empty turns it off |

Compose maps them from `devops/.env`: `WEB_PORT` (13080), `WEB_AUTH_MODE`, `WALLET_APP_CLIENT_ID`,
`WEB_GATEWAY_URL`, `WEB_KYC_API_URL`, `WEB_WALLET_API_URL`, `WEB_SANDBOX_URL`, `WEB_REALTIME_URL`.

```bash
cd clients/web
npm ci
cp .env.example .env.local     # optional: the defaults match the local compose stack
npm run dev                    # http://localhost:3000
npm run lint && npm run typecheck && npm test && npm run build
```

Or run it in compose with the `web` overlay: <http://localhost:13080> (the scripts add the `gateway` overlay with it).

## 6.2 Mobile client (Flutter)

`clients/mobile`: Flutter with Riverpod (no code generation) and `package:http`, organised in feature folders, each
with `data` (API clients), `domain` (models), `application` (providers) and `presentation` (widgets).

| Screen | What it does | Endpoints |
|---|---|---|
| Sign in | Email and password against Chabi, or create an account (`AUTH_MODE=chabi` only) | `/api/v1/auth/register`, `/login`, `/refresh`, `/logout` |
| Open your wallet | Register as a KYC customer | `POST /api/customers` |
| Wallet tab | KYC status, then the wallet: balance, available balance, money on hold, ledger | `GET /api/customers/{id}` (or `/me`), `GET /api/wallets?customerId=` (or `/me`), ledger |
| Top up | Case 3: `202 Pending`, then follows the top-up until Completed or Declined; shows a replayed request | `POST /api/wallets/{id}/top-ups`, `GET /api/top-ups/{id}` |
| Send money | Cases 4–5: recipient by customer id or wallet id; follows the transfer | `POST /api/transfers`, `GET /api/transfers/{id}` |
| Withdraw | Case 6: to a bank reference; follows the payout | `POST /api/withdrawals`, `GET /api/withdrawals/{id}` |
| Documents tab | Identity document, selfie, proof of address from camera or gallery, straight to object storage | `POST .../documents` → `PUT` presigned URL → `POST .../complete` |
| Inbox tab | The emails sent to `customer-{id}@wallet.example` | `GET {SANDBOX_URL}/api/messages?to=…` |

Configuration is passed with `--dart-define`:

| Name | Default | Meaning |
|---|---|---|
| `AUTH_MODE` | `none` | `none` (customer id kept on the device) or `chabi` |
| `CLIENT_ID` | — | `wallet-app`'s client id; required with `chabi` |
| `GATEWAY_URL` | `http://10.0.2.2:18090` | The API gateway (`10.0.2.2` is the Android emulator's address for the host): KYC on `/kyc`, Wallet on `/wallet`, live updates on `ws://…/realtime/ws` |
| `KYC_API_URL`, `WALLET_API_URL` | unset | Optional: one service directly, bypassing the gateway |
| `SANDBOX_URL` | `http://10.0.2.2:18099` | Message sandbox (dev tool, not behind the gateway) |
| `CHABI_URL` | `http://10.0.2.2:18080` | Chabi (not behind the gateway) |
| `REALTIME_URL` | unset: `{GATEWAY_URL}/realtime/ws` | Optional: Realtime directly; defined but empty turns live updates off |

```bash
cd clients/mobile
flutter pub get
flutter run                                   # Android emulator; defaults reach the host through 10.0.2.2
adb reverse tcp:19900 tcp:19900               # presigned upload URLs point at localhost:19900
flutter run --dart-define=AUTH_MODE=chabi --dart-define=CLIENT_ID=app_xxxxxxxx
flutter analyze && flutter test && flutter build apk --debug
```

The app polls every 3 seconds until a state is final. Tokens and the customer id live in the Keychain / Keystore
(`flutter_secure_storage`) and are never logged. Cleartext HTTP is allowed in debug builds only. Known limits:
password login only (no PKCE browser flow, no MFA), recipients entered by id, the Inbox works only against the local
message sandbox, and the iOS build runs in CI only when started by hand.
