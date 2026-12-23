# Product

<!-- impeccable:product-schema 1 -->

## Platform

web

## Users

Two audiences watch the same screens, usually in a recorded walkthrough video of this portfolio project:

- **Hiring managers and product-minded viewers** judge whether it looks and behaves like a real fintech wallet: sign up, get verified, top up, send money, withdraw to a bank.
- **Engineers** judge whether the system underneath is real: asynchronous sagas, Kafka events, idempotency keys, KYC screening, realtime pushes. They need to see those mechanisms at work without reading the code.

The in-app user is a fictional retail customer in Bangladesh, plus an operator who reviews KYC.

## Product Purpose

Digital Wallet is the client side of an event-driven .NET / Go microservices showcase (KYC, Screening, Wallet, Payout, Partners, Notification, Accounting, Gateway, Realtime). The clients exist to make the backend's six core cases visible and believable: onboarding with KYC, rejection by sanctions screening, top-up by card, transfer with screening, withdrawal to a bank, and failure with compensation. Success means a viewer understands each case end to end from the screen alone.

## Positioning

Every state the screen shows is real backend state reached through the gateway: pending top-ups wait for the card gateway over Kafka, transfers hold funds while Screening decides, withdrawals retry against a flaky bank, failures release holds. A developer panel can reveal the HTTP calls, idempotency keys, correlation ids and realtime events behind each step. A mock banking UI cannot show that.

## Operating Context

- Two clients with one identity: `clients/web` (Next.js 16, React 19, Tailwind 4) and `clients/mobile` (Flutter, Material 3, Riverpod). Both talk only to the YARP gateway; the message sandbox (fake email/SMS inbox) is a dev tool.
- Auth modes: `none` (demo personas picked from an "Acting as" switcher) and `chabi` (real sign-in through the Chabi identity provider with TOTP MFA, security keys, passkeys on web, recovery codes, password reset, email verification).
- Screens: overview, onboarding (KYC registration, document upload, status), wallet (balance, holds, top up, send, withdraw, transfers, withdrawals, ledger), notifications inbox, operator (customers and KYC status), security, sign-in flows.
- Consistency is eventual: states move Pending → Completed / Rejected / Failed over seconds, with realtime pushes and polling.
- The screens will be recorded for a walkthrough video, at desktop width for web and phone size for mobile.

## Capabilities and Constraints

- Currency is Bangladeshi Taka (৳, BDT). Transfers over ৳50,000 are rejected by screening (`amount-over-limit`).
- Demo personas and data are fictional; emails use `@wallet.example`; bank references use `OK-` / `FAIL-` / `FLAKY-` prefixes that drive the fake bank.
- Mobile has no passkeys (Chabi has no native passkey support); app lock uses `local_auth`.
- Playwright E2E specs and Flutter widget tests use accessible names (roles, labels, button text); redesigns must keep those names or update the tests.
- No new backend endpoints for the redesign; the dev panel may only show what the client already sends and receives.

## Brand Commitments

- Product name: **Digital Wallet** (replaces "Taka Wallet").
- B3 "Pine and mint" palette in a light and a dark theme, with a System / Light / Dark switch on web, Android and iOS; professional fintech tone (user-pinned; `DESIGN.md`).
- Plain, precise copy: say what happened and why (e.g. "Failed sanctions screening", "bank-declined"); no hype.

## Evidence on Hand

- Real system behaviour from the running stack; screenshots of both clients in `docs/screenshots/` (light, with the wallet also in dark).
- No customers, testimonials, metrics or regulatory claims exist; none may be invented. All amounts are demo money.

## Product Principles

1. Show the real state, never a fake success: pending is pending until the backend says otherwise.
2. Make the mechanism visible on demand: the consumer view stays clean, the developer panel tells the engineering story.
3. One product across web and mobile: same name, language, states and colours.
4. Every case must be recordable in one take: clear progress, clear outcome, clear reason.

## Accessibility & Inclusion

- WCAG 2.2 AA contrast in both themes; status never by colour alone (badge text plus colour).
- Keyboard and screen-reader paths stay intact; the E2E suite drives the UI by accessible names.
- Respect reduced motion.
