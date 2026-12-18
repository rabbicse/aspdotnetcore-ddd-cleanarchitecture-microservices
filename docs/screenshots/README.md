# Screenshots

The two customer apps on a local stack (`devops/scripts/up.sh`), playing the [six wallet cases](../wallet/README.md)
with fictional demo customers. Amounts are demo money in BDT; ids, keys and codes belong to throwaway accounts on a
stack that no longer exists.

## How they were made

- **Web** ([clients/web](../../clients/web/README.md)): Chromium at 1280 × 860, driven by
  [`e2e/showcase.spec.ts`](../../clients/web/e2e/showcase.spec.ts) (Playwright, the same accessible locators as the
  browser E2E tests) on a fresh stack with `AUTH_MODE=none`, then again with the `identity` overlay
  (`E2E_AUTH_MODE=chabi`) for sign-in, the MFA step and the Security page. Screening decides within a second or two,
  so the *pending* screen was taken with `screening-worker` stopped for a moment.
- **Mobile** ([clients/mobile](../../clients/mobile/README.md)): the Flutter app's **web build** (`flutter build web`,
  the same Dart code as the Android and iOS apps) rendered at phone size, 390 × 844 at 2x, in Chromium and driven
  through Flutter's semantics tree, once with `AUTH_MODE=none` and once with `AUTH_MODE=chabi`. Not a device or an
  emulator: platform features look different there (the app lock, for one, is unavailable on the web).
- PNGs quantised with `pngquant`.

## Web

| | |
|---|---|
| [01-onboarding](web/01-onboarding.png) | Case 1: the registration form (name, date of birth) |
| [02-kyc-pending](web/02-kyc-pending.png) | Registered; Screening is still checking the name |
| [03-kyc-verified](web/03-kyc-verified.png) | Verified by Screening; the wallet opens |
| [04-kyc-rejected](web/04-kyc-rejected.png) | Case 2: a name on the fictional sanctions list, rejected |
| [05-overview](web/05-overview.png) | The journey: registered, screened, wallet open |
| [06-wallet](web/06-wallet.png) | Balance, money on hold, the move-money tabs, transfers and withdrawals |
| [07-top-up](web/07-top-up.png) | Case 3: top-up form (the card gateway answers over Kafka) |
| [08-transfer](web/08-transfer.png) | Case 4: send money to another demo customer |
| [09-withdrawal](web/09-withdrawal.png) | Case 6: withdraw to a bank reference (`OK-…` is paid, `FAIL-…` declined) |
| [10-history](web/10-history.png) | Transfers (one completed, one rejected over the limit: case 5) and withdrawals (one paid out, one declined) |
| [11-ledger](web/11-ledger.png) | The wallet's ledger entries |
| [12-wallet-full](web/12-wallet-full.png) | The whole wallet page |
| [13-notifications](web/13-notifications.png) | The emails Notification sent, read from the message sandbox |
| [14-operator](web/14-operator.png) | The operator page: every customer and its KYC status |
| [15-sign-in](web/15-sign-in.png) | Sign-in through Chabi (`AUTH_MODE=chabi`), with passkeys |
| [16-mfa-step](web/16-mfa-step.png) | The second step: the authenticator app's code |
| [17-security-totp](web/17-security-totp.png) | Security page: setting up an authenticator app (QR code, setup key) |
| [18-security](web/18-security.png) | Security page: two-step sign-in on, security keys, passkeys, password, signed-in devices |

## Mobile

| | |
|---|---|
| [01-register](mobile/01-register.png) | Open your wallet: register with KYC |
| [02-kyc-pending](mobile/02-kyc-pending.png) | Checking your details (Screening still running) |
| [03-wallet](mobile/03-wallet.png) | Wallet tab: balance, top up / send / withdraw, activity |
| [04-top-up](mobile/04-top-up.png) | Top up |
| [05-send-confirm](mobile/05-send-confirm.png) | Send money: the confirmation step |
| [06-transfer-status](mobile/06-transfer-status.png) | The transfer followed to the end: money sent |
| [07-transfers](mobile/07-transfers.png) | Transfer history: sent and received |
| [08-withdrawals](mobile/08-withdrawals.png) | Withdrawal history |
| [09-withdrawal-status](mobile/09-withdrawal-status.png) | The withdrawal followed to the end: paid out |
| [10-inbox](mobile/10-inbox.png) | Inbox: the customer's emails |
| [11-sign-in](mobile/11-sign-in.png) | Sign in or create an account through Chabi (`AUTH_MODE=chabi`) |
| [12-mfa-step](mobile/12-mfa-step.png) | Two-step verification at sign-in, with *Remember this device* |
| [13-totp-setup](mobile/13-totp-setup.png) | Security: setting up an authenticator app |
| [14-security](mobile/14-security.png) | Security: two-step verification on, change password, app lock, sign out |
