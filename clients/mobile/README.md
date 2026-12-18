# Digital Wallet (mobile)

*Digital Wallet* is the Flutter app (Android and iOS) for the [digital-wallet showcase](../../docs/wallet/README.md). It covers the
customer's side of the six core cases: sign up, KYC onboarding with document upload, the wallet, top-up, P2P transfer,
withdrawal and the customer's notifications. It talks to the KYC and Wallet APIs and the Realtime WebSocket through the
[API gateway](../../microservices/Gateway/README.md) (one base URL, `GATEWAY_URL`: `/kyc`, `/wallet`, `/realtime/ws`)
and, optionally, to [Chabi](../../docs/identity.md) for login.

Screenshots (from the app's web build at phone size): [docs/screenshots](../../docs/screenshots/README.md#mobile).

## Screens and flows

| Screen | What it does | Endpoints |
|---|---|---|
| Sign in | Email and password against Chabi, or create an account (only with `AUTH_MODE=chabi`). For an account with two-step verification, Chabi answers `401 mfa_required` with an `mfa_token` (5 minutes, kept in memory only) and the screen asks for the 6-digit code from the authenticator app or a recovery code, with a *Remember this device* checkbox (`remember_device`: later password sign-ins on this phone skip the step until Chabi's `trusted_until`, the tenant's `mfa_remember_days`). The `device.token` (`chd_…`) of the first sign-in on the phone is kept in secure storage (`chabi_device_token`, kept across sign-out: it names the device, not the session) and sent as `device_token` on every `/login` and `/login/mfa`, so Chabi knows the device and sends no new-device email; a new token in an answer (Chabi did not know the old one) replaces it | `POST /api/v1/auth/register`, `/login`, `/login/mfa`, `/refresh`, `/logout` (JSON) |
| Forgot password | From the sign-in screen: Chabi emails a reset token (always `202`, so nobody learns whether an address has an account); the next screen takes the `chp_…` token, pasted as it is or as the whole link, and a new password. A reset signs out every session | `POST /api/v1/auth/password/forgot`, `/password/reset` |
| Security | Account menu (person icon) on the home screen (signed in only). Two-step verification: turn on with the password, then a QR code of the `otpauth://` URI (`qr_flutter`) for an authenticator on another device and the setup key to copy into one on this phone, then a code; the ten recovery codes are shown once. New recovery codes and turning it off need the password and a code. Change password (signs out the other devices). App lock switch. Sign out | `GET /api/v1/users/me/mfa`, `POST .../mfa/totp`, `.../mfa/totp/confirm`, `.../mfa/recovery-codes`, `.../mfa/disable`, `POST /api/v1/users/me/password` |
| App lock | Opt-in (Security screen, signed in only): asks for biometrics, falling back to the device PIN, pattern or password (`local_auth`), when the app opens and when it comes back after `APP_LOCK_AFTER_MINUTES` in the background. The app stays underneath, hidden; a device setting, kept across sign-out | none |
| Open your wallet | Register as a KYC customer: name, date of birth, optional city and country | `POST /api/customers` |
| Wallet tab | Polls the KYC status (pending, rejected with its reason, verified; drawn as the identity line), then polls until Wallet has opened the wallet; the balance, available and on hold, the *live line* (the newest operation still in progress, else the newest one, on its saga line; tap it to follow), the Top up / Send / Withdraw actions, the top-ups still being followed, and the history | `GET /api/customers/{id}` (or `/me` signed in), `GET /api/wallets?customerId=` (or `/api/wallets/me` signed in), `GET /api/wallets/{id}` |
| History (wallet tab) | Segmented control: **Activity** (the ledger), **Transfers** (sent and received: "Sent to …" / "Received from …"), **Withdrawals**; a departures board, each row with its line colour and a compact saga line; newest first, status chips (Screening / Completed / Rejected, Payout pending / Completed / Failed) with the reason code, "Load more", pull-to-refresh, an empty state per list; re-read on every live push and after each operation. Tapping a transfer or withdrawal still in progress opens its status screen | `GET .../ledger?limit=`, `GET /api/wallets/{id}/transfers?limit=50&offset=`, `.../withdrawals?limit=50&offset=` |
| Top up | Case 3: `202`, then waits up to 30 s for the card gateway. The top-up id is kept on the device (`pending_top_ups_{walletId}`) from the `202` until the top-up is final, so one still processing shows on the wallet tab as *Processing*: the refresh button re-reads it, tapping it follows it on the status screen; once *Completed* or *Declined* it shows that once and is forgotten (also when the server answers `404`/`403`). Shows when the server replayed an earlier request | `POST /api/wallets/{id}/top-ups` + `Idempotency-Key`, `GET /api/top-ups/{id}` |
| Send money | Cases 4–5: shows the ৳50,000.00 limit per transfer; recipient by customer id (looked up to a wallet) or wallet id; a confirmation step (amount, recipient and its wallet; a warning above the limit, which Screening rejects) before anything is sent; then follows the transfer through screening | `POST /api/transfers`, `GET /api/transfers/{id}` |
| Withdraw | Case 6: to a bank reference (`FAIL-…` is declined, `FLAKY-…` succeeds after retries); a confirmation step (amount, bank reference); follows the payout | `POST /api/withdrawals`, `GET /api/withdrawals/{id}` |
| Identity tab | The KYC line (Registered → Screening → Verified or Rejected), then the documents: identity document, selfie, proof of address from the camera or gallery, uploaded straight to object storage | `POST /api/customers/{id}/documents` → `PUT` presigned URL → `POST .../complete` |
| Inbox tab | The emails Notification sent to `customer-{id}@wallet.example` | `GET {SANDBOX_URL}/api/messages?to=…` |

Amounts travel as whole poisha (`long` minor units, BDT) and are shown as `৳1,234.50`; the user types taka. The app
never uses floating point for money (`lib/core/money/money.dart`).

**History paging.** Transfers and withdrawals page with `offset` (50 at a time); an item that arrived between two
pages shifts the next page by one, so items already shown are dropped by id. The ledger has no `offset`: "Load more"
asks again for a larger `limit` (50 more, up to the API's 500). A refresh re-reads from the newest as many as are
shown (`lib/features/wallet/application/wallet_history.dart`).

**Eventual consistency.** A new customer, a decision, a new wallet and a saga's outcome all appear a moment after the
request. The app polls (every 3 seconds, `lib/core/polling/poll.dart`) until the state is final, and treats a `404`
right after a write as "not there yet", not as an error.

**Idempotency.** Every top-up, transfer and withdrawal carries an `Idempotency-Key` (a UUID). The key belongs to one
attempt: retrying the same request after a timeout, a dropped connection or a `5xx` reuses it, so the server runs it at
most once; changing the amount or recipient, or a definitive answer (`2xx`, `4xx`), starts a new attempt
(`lib/core/idempotency/idempotency_keys.dart`).

## Design: Midnight Transit

One dark world whatever the system setting (`lib/core/ui/theme.dart`): a midnight page (`#070C22`), enamel surfaces
(`#0B1230`) with hairline borders, and porcelain (`#F4F1EA`) for text and for the only action colour (filled buttons
are porcelain with midnight text, outlined buttons a porcelain outline). Every operation is a transit line with its
own ink: **green** money in (top-ups, received transfers), **amber** transfers out, **cobalt** withdrawals, porcelain
the identity (KYC) line. **Scarlet** is kept for what went wrong: rejected, failed, declined and destructive actions.
No gradients, glass or glow; motion honours the system's reduce-motion setting (`MediaQuery.disableAnimations`).

- **Type.** [Overpass](https://github.com/google/fonts/tree/main/ofl/overpass) for everything, with uppercase,
  tracked station labels and tabular figures for money; Overpass Mono (ligatures off) only for ids, keys, codes and
  the developer panel. The fonts are bundled in `assets/fonts` (static instances cut from the variable fonts; SIL Open
  Font License, `OFL.txt`); nothing is fetched at run time. Overpass has no taka sign, so `TakaSign-*.ttf` (only
  U+09F3, from Noto Sans Bengali, `OFL-NotoSansBengali.txt`) is the fallback family.
- **Brand.** The wordmark *Digital Wallet* with the interchange mark (`lib/core/ui/brand.dart`): four short line
  stubs in the four inks meeting at a porcelain ring. The sign-in screen draws the network map (hidden on short
  screens so the form comes first).
- **The saga line** (`lib/core/ui/saga_line.dart`, states in `lib/core/saga/saga.dart`) is the signature widget: the
  stations of each saga, travelled part in the line's ink, the current station a ring that pulses a few beats, a
  train dot that travels (220 ms, ease-out) when the state moves on, and for a failure a dashed scarlet branch from
  the failed station to *Released* (the hold given back). Lines: KYC Registered → Screening → Verified | Rejected;
  top-up Requested → Charging → Credited | Declined; transfer Requested → Held → Screening → Posted | Rejected →
  Released; withdrawal Requested → Held → Paying out → Paid | Failed → Released. The mapping from API statuses is
  pure Dart (`wallet/domain/wallet_sagas.dart`, `onboarding/domain/kyc_saga.dart`) and unit tested; screen readers
  get one sentence per line ("Transfer line, at Screening, station 3 of 4, moving"). It is used on the KYC status,
  as the live line on the wallet, on the status screens and, compact, in the history rows.
- **Status screens** are arrival boards: the line, *En route* / *Arrived* / *Suspended*, the amount, the full saga
  line and, for a failure, a scarlet service alert with the reason code.
- **Navigation.** A station-tick bottom bar (Wallet, Identity, Inbox); the top bar carries the wordmark, the
  developer button and the account menu.
- **Tablets** (iPad and Android tablets are supported): every screen's content stops at 720 dp wide and is centred
  (`ContentWidth`); the bars keep the full width and bottom sheets stop at Material's 640 dp.

## Developer panel

The terminal icon in the top bar (also on the sign-in, register and status screens) opens a bottom sheet with a live
journal of the app's traffic, newest first (`lib/core/dev/dev_journal.dart`, `lib/app/developer_panel.dart`): every
request `ApiClient` sends (method, path and query, status, time in ms, `Idempotency-Key`, `Idempotency-Replayed`,
`X-Correlation-Id`/`traceparent` when present, whether it carried a token, or the network error), the presigned
document upload, and the Realtime socket (connects, reconnects, each push with its type, status and ids). Each entry is
tagged with its line colour. The journal is an in-memory Riverpod object (`devJournalProvider`, the last 300 entries)
injected into the API clients and the Realtime client; *Clear* empties it. Bodies are never recorded, headers only
from an allow-list, the host is dropped, and the values of `Authorization`, tokens, passwords, codes and secrets in a
query are shown as `[redacted]`.

## Layout

```text
lib/
  main.dart                  ProviderScope + WalletApp
  app/                       app shell, the gate (sign in → register → home), composition root (providers.dart)
  core/                      config (dart-defines), HTTP client + RFC 9457 errors, money, idempotency, polling, storage,
                             saga states (saga/), developer journal (dev/), theme, brand and shared widgets (ui/)
  features/
    auth/                    Chabi API (login, MFA step, password reset) and self-service API (MFA, password),
                             session repository (secure storage, single-flight refresh), sign-in and reset screens
    security/                Security screen: TOTP enrolment, recovery codes, change password, app lock, sign out
    app_lock/                biometric / device-credential lock (DeviceAuthenticator over local_auth), lock screen
    onboarding/              KYC API (customer, presigned uploads), status polling, register and documents screens
    wallet/                  Wallet API and models, balance, paged history (ledger, transfers, withdrawals), top-ups
                             followed on the device, top-up, transfer and withdrawal (with confirmation), status
    notifications/           message sandbox API, inbox
test/                        unit tests (API clients against a mocked http.Client, money, idempotency, auth, MFA, app lock,
                             pending top-ups) and widget tests of the main screens against a fake backend (history
                             paging, following a top-up, the confirmation steps)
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
| `APP_LOCK_AFTER_MINUTES` | `2` | With the app lock on, how long the app may stay in the background before it asks again |
| `REALTIME_URL` | (unset: `{GATEWAY_URL}/realtime/ws`) | Optional: Realtime's WebSocket directly (e.g. `ws://10.0.2.2:18086/ws`); defined but empty (`--dart-define=REALTIME_URL=`) turns live updates off. The wallet tab re-reads balance, followed top-ups and the history list shown on each push and after every reconnect (`lib/features/realtime`, `web_socket_channel`; signed in, the token goes as the subprotocol `access_token.<jwt>`; reconnects back off from 1 s to 30 s); pull-to-refresh and polling stay |

`10.0.2.2` is the Android emulator's address for the host machine. Tokens and the customer id live in the Keychain /
Keystore (`flutter_secure_storage`) and are never logged.

**Secure storage options** (`lib/core/storage/key_value_store.dart`). Android: flutter_secure_storage 11's default
ciphers (AES-GCM data, its key wrapped with RSA-OAEP in the Android Keystore). The old `encryptedSharedPreferences`
option (Jetpack Security) is deprecated and no longer recommended by the package since v10; values it wrote are
migrated on first read. A value that can no longer be decrypted is dropped (`resetOnError`) and the user signs in
again; Auto Backup is off (`android:allowBackup="false"`), since a restored copy could not be decrypted on another
device anyway. iOS: `KeychainAccessibility.first_unlock_this_device` (readable once the phone was unlocked after a
restart, never synced to iCloud Keychain, never restored onto another device).

**Two-step verification needs `CHABI_MFA_KEY`** on the Chabi server; without it, turning it on answers
`403 mfa_unavailable` and the Security screen says so. The reset email needs Chabi's mailer configured (with
`CHABI_MAILER=log` the token only appears in Chabi's log).

**App lock platform setup** (done): Android `MainActivity` is a `FlutterFragmentActivity`, the manifest declares
`USE_BIOMETRIC`, and the launch and normal themes have AppCompat parents (`androidx.appcompat`), as `local_auth` asks;
iOS declares `NSFaceIDUsageDescription`. The prompt is not biometric only, so a device with just a PIN works too; a
device with no screen lock cannot turn the lock on.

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
underscore), display name *Digital Wallet*, iOS 13+; plugins come in through Swift Package Manager (no Podfile). Camera and photo-library permissions are declared in `ios/Runner/Info.plist`; Android's photo picker and camera
intent need no permission.

## Test

```bash
flutter analyze
flutter test                                   # unit + widget tests; no backend, HTTP and biometrics are faked
flutter build apk --debug
flutter build ios --debug --no-codesign        # macOS with Xcode only
```

CI: [`.github/workflows/mobile-ci.yml`](../../.github/workflows/mobile-ci.yml) runs format check, analyze, tests and
the Android debug build on Linux on every push, both on Flutter 3.44.0. The unsigned iOS debug build
(`flutter build ios --debug --no-codesign` on `macos-latest`) runs only when the workflow is started by hand
(Actions > Mobile CI > Run workflow), because hosted macOS runners are often unavailable.

## Known limits

- Password login (Chabi's direct login for the public client) with TOTP or a recovery code as the second step; no
  PKCE browser flow, no security keys (WebAuthn) as the second factor.
- **No passkeys on mobile.** Chabi's passkeys are for browser apps; its docs say native Android, iOS and Flutter
  passkeys are a later stage and nothing says they work there. They would also need `assetlinks.json` and
  `apple-app-site-association` on a real domain. The app does not offer them until Chabi does.
- The reset token is pasted by hand: there are no deep links (app links / universal links) from the email.
- The app lock is a convenience over the device's own lock: the tokens are not bound to biometrics
  (`AndroidOptions.biometric` / iOS access control), so a rooted or jailbroken device can still read them.
- Biometrics are tested with a fake `DeviceAuthenticator`; the real prompt is not exercised by CI (no device).
- The recipient of a transfer is entered as a customer id or wallet id; there is no contact search.
- The history has no filters (by date, kind or status) and the ledger goes back at most 500 entries (the API's
  `limit` without an `offset`). Received transfers name the sender's wallet id only, never a name.
- A top-up is followed only on the device that made it (its id is kept locally); there is no top-up list endpoint.
- Notifications are read from the local message sandbox, so the Inbox only works against the compose stack.
- The launcher icons are still Flutter's defaults (not redrawn for *Digital Wallet*); the Android launch screen is
  midnight, the iOS launch storyboard is unchanged.
