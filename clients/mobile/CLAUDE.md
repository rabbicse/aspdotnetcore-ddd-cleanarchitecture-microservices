# CLAUDE.md: mobile client

Loaded when working in this folder; the root `CLAUDE.md` has the shared commands and cross-service rules.
Paths under `docs/`, `devops/` and `microservices/` are from the repository root.

Before changing the UI, read the root `DESIGN.md` (B3 "Pine and mint" design system) and `PRODUCT.md`.
Widget tests locate elements by accessible name (roles, labels, button text): keep those names or update the tests.

`clients/mobile` is a Flutter app (Riverpod,
`package:http`, feature folders `data/domain/application/presentation`; `flutter analyze`, `flutter test` (no backend),
`flutter build apk --debug`, `flutter build ios --debug --no-codesign` on macOS; `GATEWAY_URL` (default `http://10.0.2.2:18090`), `SANDBOX_URL`, `CHABI_URL` and `AUTH_MODE`/`CLIENT_ID`
via `--dart-define`; `mobile-ci.yml`, whose iOS job runs only on a manual dispatch; with `AUTH_MODE=chabi` it has the
MFA step at sign-in (TOTP or recovery code), forgot/reset password and a Security screen (TOTP enrolment, recovery
codes, change password, opt-in `local_auth` app lock behind `DeviceAuthenticator`); no mobile passkeys).

CI also runs `dart format --output=none --set-exit-if-changed lib test`, on Flutter 3.44.0 (`flutter analyze` fails on 3.47).
