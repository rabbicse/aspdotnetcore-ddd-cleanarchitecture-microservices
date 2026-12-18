# Wallet mobile client

The Flutter app (Android and iOS) for the [digital-wallet showcase](../../docs/wallet/README.md). It covers the
customer's side of the six core cases: sign up, KYC onboarding with document upload, the wallet, top-up, P2P transfer,
withdrawal and the customer's notifications. It talks to the KYC and Wallet APIs and the Realtime WebSocket through the
[API gateway](../../microservices/Gateway/README.md) (one base URL, `GATEWAY_URL`: `/kyc`, `/wallet`, `/realtime/ws`)
and, optionally, to [Chabi](../../docs/identity.md) for login.

## Screens and flows

| Screen | What it does | Endpoints |
|---|---|---|
| Sign in | Email and password against Chabi, or create an account (only with `AUTH_MODE=chabi`) | `POST /api/v1/auth/register`, `/login`, `/refresh`, `/logout` (JSON) |
| Open your wallet | Register as a KYC customer: name, date of birth, optional city and country | `POST /api/customers` |
| Wallet tab | Polls the KYC status (pending, rejected with its reason, verified), then polls until Wallet has opened the wallet; balance, available balance, money on hold and the ledger | `GET /api/customers/{id}` (or `/me` signed in), `GET /api/wallets?customerId=` (or `/api/wallets/me` signed in), `GET /api/wallets/{id}`, `GET .../ledger?limit=50` |
| Top up | Case 3; shows when the server replayed an earlier request | `POST /api/wallets/{id}/top-ups` + `Idempotency-Key` |
| Send money | Cases 4–5: recipient by customer id (looked up to a wallet) or wallet id; then follows the transfer through screening | `POST /api/transfers`, `GET /api/transfers/{id}` |
| Withdraw | Case 6: to a bank reference (`FAIL-…` is declined, `FLAKY-…` succeeds after retries); follows the payout | `POST /api/withdrawals`, `GET /api/withdrawals/{id}` |
| Documents tab | Identity document, selfie, proof of address from the camera or gallery, uploaded straight to object storage | `POST /api/customers/{id}/documents` → `PUT` presigned URL → `POST .../complete` |
| Inbox tab | The emails Notification sent to `customer-{id}@wallet.example` | `GET {SANDBOX_URL}/api/messages?to=…` |

Amounts travel as whole poisha (`long` minor units, BDT) and are shown as `৳1,234.50`; the user types taka. The app
never uses floating point for money (`lib/core/money/money.dart`).

**Eventual consistency.** A new customer, a decision, a new wallet and a saga's outcome all appear a moment after the
request. The app polls (every 3 seconds, `lib/core/polling/poll.dart`) until the state is final, and treats a `404`
right after a write as "not there yet", not as an error.

**Idempotency.** Every top-up, transfer and withdrawal carries an `Idempotency-Key` (a UUID). The key belongs to one
attempt: retrying the same request after a timeout, a dropped connection or a `5xx` reuses it, so the server runs it at
most once; changing the amount or recipient, or a definitive answer (`2xx`, `4xx`), starts a new attempt
(`lib/core/idempotency/idempotency_keys.dart`).

## Layout

```text
lib/
  main.dart                  ProviderScope + WalletApp
  app/                       app shell, the gate (sign in → register → home), composition root (providers.dart)
  core/                      config (dart-defines), HTTP client + RFC 9457 errors, money, idempotency, polling, storage
  features/
    auth/                    Chabi API, session repository (secure storage, single-flight refresh), sign-in screen
    onboarding/              KYC API (customer, presigned uploads), status polling, register and documents screens
    wallet/                  Wallet API and models, balance/ledger, top-up, transfer, withdrawal, saga status
    notifications/           message sandbox API, inbox
test/                        unit tests (API clients against a mocked http.Client, money, idempotency, auth)
                             and widget tests of the main screens against a fake backend
```

Each feature has `data` (API clients), `domain` (models), `application` (Riverpod providers) and `presentation`
(widgets). State management is [Riverpod](https://riverpod.dev) without code generation; HTTP is `package:http`.

## Configuration (`--dart-define`)

| Name | Default | Meaning |
|---|---|---|
| `AUTH_MODE` | `none` | `none`: no login (the Docker stack runs with auth off), the customer id is kept on the device. `chabi`: sign in through Chabi and send `Authorization: Bearer`; the customer and the wallet then come from `GET /api/customers/me` and `GET /api/wallets/me` (both `404` with auth off, hence the id kept on the device in `none`) |
| `CLIENT_ID` | — | The `wallet-app` client id (`app_…`) that `identity-init` prints; required with `AUTH_MODE=chabi` |
| `GATEWAY_URL` | `http://10.0.2.2:18090` | The API gateway. KYC is `{GATEWAY_URL}/kyc`, Wallet `{GATEWAY_URL}/wallet`, live updates `ws://…/realtime/ws` (`https` gives `wss`); the gateway strips the prefix and forwards `Authorization` and `Idempotency-Key` unchanged |
| `KYC_API_URL` | (unset) | Optional: KYC API directly, bypassing the gateway (e.g. `http://10.0.2.2:8080`) |
| `WALLET_API_URL` | (unset) | Optional: Wallet API directly, bypassing the gateway (e.g. `http://10.0.2.2:18081`) |
| `SANDBOX_URL` | `http://10.0.2.2:18099` | Message sandbox (Notification's outbox); a dev tool, not behind the gateway |
| `CHABI_URL` | `http://10.0.2.2:18080` | Chabi (the identity provider, not behind the gateway) |
| `REALTIME_URL` | (unset: `{GATEWAY_URL}/realtime/ws`) | Optional: Realtime's WebSocket directly (e.g. `ws://10.0.2.2:18086/ws`); defined but empty (`--dart-define=REALTIME_URL=`) turns live updates off. The wallet tab re-reads balance and ledger on each push and after every reconnect (`lib/features/realtime`, `web_socket_channel`; signed in, the token goes as the subprotocol `access_token.<jwt>`; reconnects back off from 1 s to 30 s); pull-to-refresh and polling stay |

`10.0.2.2` is the Android emulator's address for the host machine. Tokens and the customer id live in the Keychain /
Keystore (`flutter_secure_storage`) and are never logged.

## Run it

Start the stack first (see [devops/README.md](../../devops/README.md)); add the `minio` overlay for documents and
`identity` for login. The compose ports listen on `127.0.0.1` of the host.

**Android emulator**

```bash
cd clients/mobile
flutter pub get
flutter run                                    # defaults reach the host through 10.0.2.2

# Document uploads go to the presigned URL KYC returns, http://localhost:19900/...; forward it to the host:
adb reverse tcp:19900 tcp:19900

# Signed in through Chabi:
flutter run --dart-define=AUTH_MODE=chabi --dart-define=CLIENT_ID=app_xxxxxxxx
```

With `adb reverse` for every port (`18090`, `18099`, `18080`, `19900`) a physical Android device on USB works too:
pass `--dart-define=GATEWAY_URL=http://localhost:18090` and so on. The stack needs the `gateway` overlay (in `all`).

**iOS simulator** (macOS with Xcode)

```bash
cd clients/mobile
flutter pub get
flutter run -d "iPhone 16" \
  --dart-define=GATEWAY_URL=http://localhost:18090 \
  --dart-define=SANDBOX_URL=http://localhost:18099 \
  --dart-define=CHABI_URL=http://localhost:18080
```

The simulator shares the Mac's `localhost`, so the presigned upload URLs work as they are.

**Cleartext HTTP is allowed in debug builds only.** Android: `android/app/src/debug` adds a network security config
that permits it; release builds keep the default (HTTPS only). iOS: the build phase *Allow Local HTTP (Debug)* adds
`NSAllowsLocalNetworking` to the built `Info.plist` of Debug builds; Release and Profile keep App Transport Security's
defaults. (The app's HTTP goes through `dart:io`, which ATS does not govern; the exception covers anything that uses
the platform's networking.) Bundle id `dev.rabbicse.walletMobile` (Android: `dev.rabbicse.wallet_mobile`; iOS ids allow no
underscore), display name *Wallet*, iOS 13+; plugins come in through Swift Package Manager (no Podfile). Camera and photo-library permissions are declared in `ios/Runner/Info.plist`; Android's photo picker and camera
intent need no permission.

## Test

```bash
flutter analyze
flutter test                                   # unit + widget tests; no backend, HTTP is faked
flutter build apk --debug
flutter build ios --debug --no-codesign        # macOS with Xcode only
```

CI: [`.github/workflows/mobile-ci.yml`](../../.github/workflows/mobile-ci.yml) runs format check, analyze, tests and
the Android debug build on Linux on every push, both on Flutter 3.44.0. The unsigned iOS debug build
(`flutter build ios --debug --no-codesign` on `macos-latest`) runs only when the workflow is started by hand
(Actions > Mobile CI > Run workflow), because hosted macOS runners are often unavailable.

## Known limits

- Password login only (Chabi's direct login for the public client); no PKCE browser flow, no MFA.
- The recipient of a transfer is entered as a customer id or wallet id; there is no contact search.
- Notifications are read from the local message sandbox, so the Inbox only works against the compose stack.
