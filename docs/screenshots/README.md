# Screenshots

The two customer apps of the **Digital Wallet** on a local stack (`devops/scripts/up.sh`), in their B3 *Pine and mint*
design, playing the [six wallet cases](../wallet/README.md) with fictional demo customers. Amounts are demo money in
BDT; ids, keys and codes belong to throwaway accounts on a stack that no longer exists.

Both apps have a light and a dark theme (System, the default, follows the device). The shots are in the **light**
theme, B3's signature (the pine shell on a mint page); the wallet is also taken in **dark**: `06-wallet-dark` and
`12-wallet-full-dark` (web) and `03-wallet-dark` (mobile).

## How they were made

- **Web** ([clients/web](../../clients/web/README.md)): Chromium at 1440 × 900 (the desktop shell with the pine
  rail), driven by [`e2e/showcase.spec.ts`](../../clients/web/e2e/showcase.spec.ts) (Playwright, the same accessible
  locators as the browser E2E tests) on a fresh stack with `AUTH_MODE=none`, then again with the `identity` overlay
  (`E2E_AUTH_MODE=chabi`) for sign-in, the MFA step and the Security page. Each shot names its theme (light unless it
  asks for dark); the app is left on System and the shot emulates the device's colour scheme. Screening decides within
  a second or two, so the *pending* screen was taken with `screening-worker` paused for a moment. Full-page shots (the
  whole wallet, the Security page) grow the viewport to the page's height, so the rail runs the whole height and the
  top line stays at the top. `23-mobile-web` is the same web app at 390 × 844 at 2x.
- **Mobile** ([clients/mobile](../../clients/mobile/README.md)): the Flutter app's **web build** (`flutter build web`,
  the same Dart code as the Android and iOS apps) rendered at phone size, 390 × 844 at 2x, in Chromium and driven
  through Flutter's semantics tree by [`tool/showcase.mjs`](../../clients/mobile/tool/showcase.mjs) (its header says
  how to build and run it), once with `AUTH_MODE=none` and once with `AUTH_MODE=chabi`. Not a device or an emulator:
  platform features look different there (the app lock, for one, is unavailable on the web).
- PNGs quantised with `pngquant`.

## Web

| | |
|---|---|
| [01-onboarding](web/01-onboarding.png) | Case 1: the registration form (name, date of birth) |
| [02-kyc-pending](web/02-kyc-pending.png) | Registered; the identity line waits at Screening while it checks the name |
| [03-kyc-verified](web/03-kyc-verified.png) | Verified by Screening; the wallet opens |
| [04-kyc-rejected](web/04-kyc-rejected.png) | Case 2: a name on the fictional sanctions list, rejected |
| [05-overview](web/05-overview.png) | The overview: the network map of the six cases, your journey, the cases |
| [06-wallet](web/06-wallet.png) | Balance, money on hold, the live line (here a declined withdrawal) and the Move money tabs |
| [06-wallet-dark](web/06-wallet-dark.png) | The same wallet in the dark theme |
| [07-top-up](web/07-top-up.png) | Case 3: top-up form (the card gateway answers over Kafka) |
| [08-transfer](web/08-transfer.png) | Case 4: send money to another demo customer |
| [09-withdrawal](web/09-withdrawal.png) | Case 6: withdraw to a bank reference (`OK-…` is paid, `FAIL-…` declined) |
| [10-history](web/10-history.png) | Transfers, each on its saga line: one completed, one rejected over the limit (case 5) |
| [11-ledger](web/11-ledger.png) | The wallet's ledger entries |
| [12-wallet-full](web/12-wallet-full.png) | The whole wallet page: transfers, withdrawals (one paid out, one declined) and the ledger |
| [12-wallet-full-dark](web/12-wallet-full-dark.png) | The whole wallet page in the dark theme |
| [13-notifications](web/13-notifications.png) | The emails Notification sent, read from the message sandbox |
| [14-operator](web/14-operator.png) | The operator page: every customer and its KYC status |
| [15-sign-in](web/15-sign-in.png) | Sign-in through Chabi (`AUTH_MODE=chabi`), with passkeys |
| [16-mfa-step](web/16-mfa-step.png) | The second step: the authenticator app's code |
| [17-security-totp](web/17-security-totp.png) | Security page: setting up an authenticator app (QR code, setup key) |
| [18-security](web/18-security.png) | Security page: two-step sign-in on, security keys, passkeys, password, signed-in devices |
| [19-network-map](web/19-network-map.png) | The network map: onboarding, top-up, transfer and withdrawal lines through the wallet interchange, and the failure branches |
| [20-developer-panel](web/20-developer-panel.png) | The developer panel after a top-up: the `POST` with its `Idempotency-Key`, the reads after it and a realtime push |
| [21-transfer-rejected](web/21-transfer-rejected.png) | Case 5's arrival board: transfer rejected by Screening (`amount-over-limit`), hold released |
| [22-withdrawal-failed](web/22-withdrawal-failed.png) | Case 6's arrival board: the bank declines a `FAIL-…` reference (`bank-declined`), hold released |
| [23-mobile-web](web/23-mobile-web.png) | The web app on a phone (390 × 844): top bar, bottom tabs and the tall network map |

## Mobile

| | |
|---|---|
| [01-register](mobile/01-register.png) | Open your wallet: register with KYC, the KYC route ahead |
| [02-kyc-pending](mobile/02-kyc-pending.png) | Checking your details: the identity line at Screening |
| [03-wallet](mobile/03-wallet.png) | Wallet tab: balance, the live line (a declined withdrawal), top up / send / withdraw, activity |
| [03-wallet-dark](mobile/03-wallet-dark.png) | The same wallet tab in the dark theme |
| [04-top-up](mobile/04-top-up.png) | Top up, with the top-up route |
| [05-send-confirm](mobile/05-send-confirm.png) | Send money: the confirmation step |
| [06-transfer-status](mobile/06-transfer-status.png) | The transfer's arrival board: money sent |
| [07-transfers](mobile/07-transfers.png) | Transfer history: sent and received, each on its saga line |
| [08-withdrawals](mobile/08-withdrawals.png) | Withdrawal history: one paid out, one declined |
| [09-withdrawal-status](mobile/09-withdrawal-status.png) | The withdrawal's arrival board: paid out |
| [10-inbox](mobile/10-inbox.png) | Inbox: the customer's emails |
| [11-sign-in](mobile/11-sign-in.png) | Sign in or create an account through Chabi (`AUTH_MODE=chabi`) |
| [12-mfa-step](mobile/12-mfa-step.png) | Two-step verification at sign-in, with *Remember this device* |
| [13-totp-setup](mobile/13-totp-setup.png) | Security: setting up an authenticator app |
| [14-security](mobile/14-security.png) | Security: two-step verification on, change password, app lock, sign out |
| [15-developer-sheet](mobile/15-developer-sheet.png) | The developer sheet after a withdrawal: the `POST` with its `Idempotency-Key` among the reads and pushes |
| [16-withdrawal-failed](mobile/16-withdrawal-failed.png) | The arrival board of a withdrawal to a `FAIL-…` reference: suspended at Failed (`bank-declined`), hold released |
