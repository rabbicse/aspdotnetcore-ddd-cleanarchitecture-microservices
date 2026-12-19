# CLAUDE.md: Notification

Loaded when working in this folder; the root `CLAUDE.md` has the shared commands and cross-service rules.
Paths under `docs/`, `devops/` and `microservices/` are from the repository root.

**Notification**: worker only; emails `customer-{customerId}@wallet.example` over SMTP (MailKit) on `wallet.events` and
`kyc.customer-rejected.v1`. Its notifications log commits outside the inbox transaction and is keyed by a business
key (template + wallet/top-up/transfer/withdrawal id), so a sent email is never re-sent even under a new event id;
`Sending` is recorded before SMTP (at least once in that crash window, stable `Message-ID`).
