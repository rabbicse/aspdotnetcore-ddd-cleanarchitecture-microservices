# Digital Wallet: web client

The browser front end of the [digital-wallet showcase](../../docs/wallet/README.md). It drives the six core cases
end to end against the real services: register with KYC, get screened and verified, watch the wallet open, top up,
send money to another customer, withdraw to a bank, and read the notifications that come out the other end.

Next.js (App Router, TypeScript strict), React 19 and Tailwind CSS. No UI kit, no state library, no data-fetching
library: the whole client is a few small modules you can read in one sitting.

## Design: Midnight Transit

Money moves like a metro network: every operation is a line whose stations are the backend's real states, and the
customer watches the train reach its terminus. The direction contract is
[`.impeccable/surfaces/clients-web.md`](../../.impeccable/surfaces/clients-web.md); the product record is
[`PRODUCT.md`](../../PRODUCT.md).

- **Palette** ([`app/globals.css`](app/globals.css), Tailwind 4 tokens under `@theme`). Midnight enamel ground
  (`#070C22` page, `#0B1230` panels, `#1B2550` rules), porcelain `#F4F1EA` for text and the only action colour (primary
  buttons are porcelain fills with midnight text). Line inks, strictly assigned: green `#22B14C` money in (top-up,
  transfer received), amber `#FFC20E` transfer out, cobalt `#2F6BFF` withdrawal to a bank, porcelain for identity (KYC).
  Scarlet `#E21D2D` only for alerts: rejected, failed, declined, destructive. Muted text is porcelain mixed into the
  panel colour, never grey. Dark only.
- **Type.** Overpass for everything (self-hosted through `next/font`), uppercase and tracked for station names,
  section titles and buttons; Overpass Mono only for ids, keys and the developer panel. Tabular figures wherever money
  appears.
- **Shell** ([`components/app-shell.tsx`](components/app-shell.tsx)). A station rail on the left (the wordmark with
  its interchange mark, the pages as stations on one line, and "Service status": realtime Live or Polling, and the
  local time); the banner with "Acting as" (or the signed-in user and Sign out) and the Developer toggle. Below
  1024 px the rail becomes a top bar and a bottom tab bar.
- **The saga line** ([`components/saga-line.tsx`](components/saga-line.tsx), stations from
  [`lib/saga.ts`](lib/saga.ts)). KYC: Registered → Screening → Verified | Rejected. Top-up: Requested → Charging →
  Credited | Declined. Transfer: Requested → Held → Screening → Posted | Rejected → Released. Withdrawal: Requested →
  Held → Paying out → Paid | Failed → Released. The current station is a ring with a slow pulse; when the state moves
  on, the train travels to the next station (220 ms, exponential ease-out) and the station fills; a failure branches
  off at 45° in scarlet, with dashes to "Released" where a hold is given back. Stations come only from what the client
  reads (statuses, reason codes) or sent itself. Reduced motion: no travel, no pulse.
- **Where it shows.** The overview's network map of the six cases (each case plate links to its screen; "you are here"
  on the identity line); the KYC status; the wallet's live line (the newest operation in flight, else the newest one);
  the departures board (transfers and withdrawals: line chip, direction, counterparty, the line in miniature, amount,
  status badge, time, and a reason code as a service alert); and the arrival board, the status panel under each money
  form, where at the terminus one outcome owns the panel.

## Developer panel

The button **Developer** in the banner (or the <kbd>`</kbd> key, outside text fields) opens a panel docked on the
right (a drawer below 1280 px, a bottom sheet on phones); it remembers whether it was open (`localStorage`). It is a
journal of what this browser sends and receives, newest first, tagged with the line's ink:

- every call the app makes: through the gateway (`/backend/kyc|wallet/…` shown as `/kyc|wallet/…`), to the message
  sandbox, to this app's own route handlers (`/api/session/…`, `/api/account/…`, `/api/realtime`) and the document
  upload to object storage (host and path only: the query holds the presigned signature), with method, status, time
  in ms, `Idempotency-Key`, `X-Correlation-Id` (the gateway's, from the response), `traceparent` when present, and
  `Idempotency-Replayed`;
- every realtime push (event, status, ids) and each socket open and close.

It is fed by an in-memory bus, [`lib/devbus.ts`](lib/devbus.ts), that the fetch layer (`lib/api/http.ts`,
`lib/client/session-api.ts`, the upload in `lib/api/kyc.ts`) and `lib/client/use-realtime.ts` write to. No backend
endpoint, nothing stored. Only those headers are ever kept: no bodies (passwords, codes), no cookies, no
`Authorization` (the browser never holds a token for the APIs anyway). Pause stops recording; Clear empties it.

## Pages

| Page | What it does | Backend |
|---|---|---|
| `/` Overview | The network map of the six cases, and where the customer is in the journey: registered → screened → verified → wallet open | KYC, Wallet |
| `/onboarding` | Register (`POST /api/customers`), then poll the KYC status until Screening (or an operator) decides. Optional document upload | KYC, MinIO |
| `/wallet` | Balance, available balance (balance minus holds). Top up, send, withdraw. Transfers (sent and received) and withdrawals from Wallet's history API, each followed until its saga ends; the ledger. "Load more" on all three | Wallet |
| `/notifications` | The customer's emails from the message sandbox (`customer-{id}@wallet.example`) | Message sandbox |
| `/operator` | Demo back office: every customer, paged, with KYC's manual verify and reject (handy when Screening is not running). With Chabi, only for users with `kyc:read` or `kyc:review` (link and page) | KYC |
| `/sign-in` | Chabi sign-in and registration; the second step for users with MFA (authenticator code, recovery code or security key); passkey sign-in (only with `AUTH_MODE=chabi`, like the pages below) | Chabi |
| `/security` | Two-step sign-in with an authenticator app (QR code, recovery codes shown once, new codes, turn off), security keys, passkeys, change password, signed-in devices (sign one out), email verification status | Chabi |
| `/forgot-password`, `/reset-password` | Ask for a reset link; set a new password with the token from the email (`?token=chp_…`) | Chabi |
| `/verify-email` | Confirm the address with the token from the email (`?token=chv_…`, a button, so mail scanners cannot use it up); send a new link | Chabi |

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
- **History** ([`lib/client/use-history.ts`](lib/client/use-history.ts), rules in [`lib/history.ts`](lib/history.ts),
  the same as the mobile app's). The wallet screen lists the wallet's transfers, sent and received
  (`GET /api/wallets/{id}/transfers`), and withdrawals (`.../withdrawals`), newest first, with status badges and
  Screening's rejection or Payout's failure reason, read from the server, so they are the same in every browser and
  survive a reload. Transfers and withdrawals page with `offset` ("Load more", 50 at a time; items already shown are
  dropped by id, since one that arrives meanwhile shifts the next page). The ledger has no `offset`: its "Load more"
  asks again with `limit` 50 higher, up to 500. A transfer in `Screening` or a withdrawal `PayoutPending` is re-read
  every 2 s until it ends; then balance and ledger reload at once. Every list is re-read from the newest (as many as
  are shown) on a live push, after a started operation and on the page's poll.
- **Live updates** ([`lib/client/use-realtime.ts`](lib/client/use-realtime.ts)). The wallet screen opens a WebSocket to
  the [Realtime](../../microservices/Realtime/README.md) service and re-reads balance, transfers, withdrawals and ledger when a push about the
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
        ──/api/session/*──────► sign in / out, MFA,    ──► CHABI_URL             (Chabi, AUTH_MODE=chabi)
                                 passkeys, recovery
        ──/api/account/*──────► security page          ──► CHABI_URL/api/v1/users/me/*
        ──WebSocket────────────────────────────────────► REALTIME_PUBLIC_URL     (gateway /realtime/ws ──► Realtime)
```

All API traffic goes through the [API gateway](../../microservices/Gateway/README.md) (YARP): the proxy prefixes the
path with the service's gateway route (`/backend/wallet/api/wallets/me` → `{GATEWAY_URL}/wallet/api/wallets/me`), and
the gateway strips it again before the service. `KYC_API_URL` or `WALLET_API_URL`, when set, send that service's calls
straight to it instead (a service run on its own). The message sandbox is a dev tool, not a platform service, and the
gateway has no route for it, so `/backend/sandbox` stays direct.

The browser only calls its own origin, so neither the gateway nor the services need CORS for it. The proxy forwards a
short allow-list of headers (`Content-Type`, `Accept`, `Idempotency-Key`, `If-Match`, `X-Correlation-Id`,
`X-Read-After`), adds `X-Forwarded-For` with the browser's address (the gateway trusts the web container, so each
browser has its own rate-limit bucket; `WEB_TRUSTED_PROXY_HOPS` counts proxies in front of this app, default 0), and
passes back `Location`, `Idempotency-Replayed`, `Retry-After`, `ETag`, `X-Read-After` and the gateway's
`X-Correlation-Id`. A `Location` on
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
  page needs a user with Chabi's `operator` role: the link shows, and `/operator` opens, only for a token with
  `kyc:read` or `kyc:review`.
- **What Chabi switches on with the `identity` overlay** (`devops/compose/compose.identity.yml`, [docs/identity.md](../../docs/identity.md)):
  - **Two-step sign-in (MFA).** A right password for a user with MFA is Chabi's `401 mfa_required`; the route
    handler keeps its `mfa_token` in an httpOnly cookie (`wallet_mfa`, 5 minutes, path `/api/session`) and the page
    asks for the second step: a code from the authenticator app or a recovery code (`POST /api/session/mfa` →
    Chabi's `/auth/login/mfa`), or a **security key** (`/api/session/mfa/webauthn` for the challenge,
    `navigator.credentials.get`, then the answer to `/api/session/mfa`). "Remember this browser" sends
    `remember_device`, which skips the step for the tenant's `mfa_remember_days`.
  - **Passkeys** (`CHABI_PASSKEYS=true`): "Sign in with a passkey" (`/api/session/passkey/start` and `/finish`) needs
    no email or password and no second step. Passkeys and security keys are added on `/security`; wallet-app's
    `webauthn_rp_id` (`localhost`) and `webauthn_origins` must list the page's origin (`IDENTITY_WEBAUTHN_ORIGINS`).
    [`lib/webauthn.ts`](lib/webauthn.ts) converts Chabi's JSON options (base64url) to `ArrayBuffer`s and the
    browser's answer back to `toJSON()` form, by hand, so browsers without `parseCreationOptionsFromJSON` work too.
  - **Known devices.** wallet-app tracks devices: the first sign-in in a browser returns a device token, kept in the
    httpOnly cookie `wallet_dt` (path `/api/session`, kept after sign-out: it names the browser) and sent with every
    later sign-in, so a known browser gets no new-device email. The browser's `User-Agent` is passed on, so Chabi
    names devices and sessions after it.
  - **Password reset and email verification.** Chabi's emails link to `/reset-password?token=…` and
    `/verify-email?token=…` (`IDENTITY_WEB_URL`); with the `notification` overlay they land in the message sandbox.
  - **The security page** goes through `/api/account/{path}` → Chabi's `/api/v1/users/me/{path}`
    ([`lib/server/account.ts`](lib/server/account.ts)): an allow-list of routes, each with the body fields it may
    pass, the access token added on the server. The TOTP setup's `otpauth://` address is drawn as a QR code (SVG) on
    the server (`qrcode`), so it goes to no third party. The secret and the recovery codes reach the page (they must
    be shown once); tokens still never do.
- **Route protection** ([`proxy.ts`](proxy.ts), Next.js 16's `middleware.ts`): with `AUTH_MODE=chabi` a page asked for
  without a session redirects to `/sign-in?returnTo=<page>`, and the sign-in returns there; `returnTo` is honoured only
  as a path on this site ([`lib/return-to.ts`](lib/return-to.ts)). `/operator` redirects users without the operator
  permissions. With `AUTH_MODE=none` nothing changes.
- **A session lost mid-use.** When Chabi refuses the refresh token (or a session was ended from another device), the
  proxy answers `401` with `x-session: expired`; the page sends the user to sign-in and back afterwards.
- **Signing out** ends the session at Chabi and removes what the browser kept for the user (`wallet-web:customer:*` in
  `localStorage`, and `wallet-web:operations:*`, where older versions kept the transfer and withdrawal history).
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
| `npm test` | Vitest: API client, money, idempotency, saga lines, the developer journal (and that it never keeps a token), proxy and token helpers, the Chabi sign-in, MFA, passkey, recovery and account route handlers (fetch mocked), WebAuthn conversion, `returnTo`, route protection |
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
| `showcase.spec.ts` | Not a test: saves the README screenshots ([docs/screenshots/web](../../docs/screenshots/web)) from a fresh stack with fictional demo customers; with `E2E_AUTH_MODE=chabi`, sign-in, the MFA step and the Security page. Runs only when `SHOWCASE_DIR` names the output folder, so CI skips it |
| `auth.spec.ts` | Chabi mode only (`E2E_AUTH_MODE=chabi`): route protection and `returnTo`, sign-up, TOTP enrolment (codes computed in the test, RFC 6238, [`e2e/totp.ts`](e2e/totp.ts)), sign-in with a code and a recovery code, email verification and password reset through the sandbox's emails, passkeys and a security key on Chromium's virtual authenticator (CDP `WebAuthn.addVirtualAuthenticator`), password change |

Every run registers new customers (names unique to the run), so the suite can run again and again on a long-lived
stack. The tests wait with `expect(...).toPass()` and the Storyline budgets (onboarding 120 s, sagas 60 s, payouts
240 s, emails 90 s), never fixed sleeps for an outcome. Run it against a stack **without** the `identity` overlay
(`AUTH_MODE=none`): the tests play customers through the header's demo-customer picker, not Chabi.

`auth.spec.ts` is the other way round: it runs only with `E2E_AUTH_MODE=chabi`, against a stack **with** the
`identity` overlay (and `notification`, for the emails), and the six-case specs skip then. It signs in and out many
times within a minute, all from the web server's one address, so raise Chabi's per-address limit for it
(`CHABI_RATE_LIMIT_PER_MINUTE=600`, `CHABI_RATE_LIMIT_BURST=200` in `devops/.env`; the defaults answer "Too many
attempts" part way through):

```bash
devops/scripts/up.sh postgres notification web gateway identity    # first start: copy WALLET_APP_CLIENT_ID (identity-init's log)
E2E_WEB_URL=http://localhost:13080 E2E_AUTH_MODE=chabi npx playwright test e2e/auth.spec.ts
```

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
  api/session/…            sign in, register, sign out, who am I, MFA step, passkeys, reset, verification (Chabi mode)
  api/account/[...path]    the security page's calls to Chabi's /users/me (allow-listed)
  security, sign-in, forgot-password, reset-password, verify-email   the Chabi pages
proxy.ts                   route protection (Chabi mode)
components/                screens, the shell (app-shell.tsx), the saga line, the network map, the developer panel, UI building blocks (ui.tsx)
lib/api/                   typed clients: http.ts (problem details), kyc.ts, wallet.ts, sandbox.ts
lib/client/                identity (who am I acting as), polling, history paging, localStorage
lib/server/                config, proxy helpers, Chabi calls, session cookies, sign-in and account handlers (server only)
lib/webauthn.ts            WebAuthn JSON <-> ArrayBuffer (browser)
lib/saga.ts                stations of each saga line, from statuses
lib/devbus.ts              the developer panel's journal (in memory)
lib/money.ts, lib/idempotency.ts, lib/return-to.ts, lib/history.ts
```
