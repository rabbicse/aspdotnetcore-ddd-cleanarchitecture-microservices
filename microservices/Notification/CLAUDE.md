# CLAUDE.md: Notification

Loaded when working in this folder; the root `CLAUDE.md` has the shared commands and cross-service rules.
Paths under `docs/`, `devops/` and `microservices/` are from the repository root.

**Notification**: worker only; emails `customer-{customerId}@wallet.example` over SMTP (MailKit) on `wallet.events` and
`kyc.customer-rejected.v1`. Its notifications log commits outside the inbox transaction and is keyed by a business
key (template + wallet/top-up/transfer/withdrawal id), so a sent email is never re-sent even under a new event id;
`Sending` is recorded before SMTP (at least once in that crash window, stable `Message-ID`).

DDD shape (`.claude/skills/kyc-ddd-patterns`): `CustomerNotification` decides (`TryBeginAttempt` returns
`NotNeeded`/`Started`/`Resending`; the handler only acts on it), its key is the `DeduplicationKey` value object
(template + business fact; the template comes from the key), the port `INotificationRepository` lives in the Domain,
and `Version` (bumped by the aggregate, `IsConcurrencyToken`) makes the loser of two workers starting one attempt
fail with `ConcurrencyConflictException` before it sends; the consumer's retry then finds the row `Sent`. A worker
whose email already went out never loses that way: if its `Sent` save conflicts (another worker began a resend
meanwhile), it reloads and `ConfirmSent`s the row, so `Sent` always wins.
**No domain events, on purpose:** Notification publishes nothing (no outbox), so its state changes raise none; add
them only when something must react to a notification inside or outside the service.
