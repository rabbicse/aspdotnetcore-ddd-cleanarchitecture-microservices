# Notification: low-level design

Service folder: [`microservices/Notification`](../../../microservices/Notification/README.md). The README is the
detailed reference; this page summarises the design in the shape shared by every service LLD.

## 1. Purpose and boundaries

Notification turns the events customers care about into emails and keeps a log of every message it sends.

- **Owns**: the `Notification` aggregate (class `CustomerNotification`, table `notifications`), the notifications log,
  and its own PostgreSQL database `notification`.
- **Consumes**: `wallet.events` and `kyc.customers`. It is a consumer only.
- **Never**: exposes an HTTP API, calls another service over HTTP, publishes domain events (only `notification.dlq`),
  receives or stores personal data, or logs an address or a message body. Recipients are synthetic addresses
  `customer-{customerId}@wallet.example` (RFC 2606 domain); a real contact lookup is out of scope.

## 2. Project structure

Slim KYC layout; dependencies point inward:
`Notification.Worker → Notification.Infrastructure → Notification.Application → Notification.Domain`.

| Project | Contents |
|---|---|
| `src/Core/Notification.Domain` | `Notifications/` (`CustomerNotification`, `DeduplicationKey`, `AttemptStart`, `NotificationTemplate`, `NotificationStatus`, `NotificationChannel`, the port `INotificationRepository`), `SeedWork/` (`AggregateRoot`, `DomainException`, `ConcurrencyConflictException`). Only dependency: `Mehedi.Core.SharedKernel`. |
| `src/Application/Notification.Application` | `Abstractions/Email` (`IEmailSender`, `EmailMessage`), `IntegrationEvents/Consumed` (consumed event copies, `NotificationFanOut`), `IntegrationEvents/NotificationTopics`, `UseCases/Notifications` (`SendNotificationCommand` + handler + validator, `Templates/` with `NotificationTemplates` and `MoneyFormatter`), `Behaviors/ValidationBehavior` |
| `src/Infrastructures/Notification.Infrastructure` | `Email/` (MailKit `SmtpEmailSender`, `SmtpOptions`, `MimeMessageFactory`), `Messaging/ConsumerSettings`, `Persistence/` (`NotificationDbContext`, configuration, `NotificationRepository`, migrations), `Observability/` |
| `src/Presentation/Notification.Worker` | the only host: Kafka consumer behind the inbox, `/health/live` and `/health/ready` |
| `tests/` | Domain, Application, Infrastructure unit tests, Worker tests, Infrastructure integration tests |

## 3. Domain model

`CustomerNotification : AggregateRoot<Guid>` (id is a UUID v7) is one message to one customer about one business fact.

| Member | Meaning |
|---|---|
| `DeduplicationKey` | business identity, unique: `{Template}:{reference}` (see the table below), a value object built by `DeduplicationKey.Create(template, reference)`; `Create` takes the template from the key, so the two cannot disagree |
| `SourceEventId`, `SourceEventName` | the event that caused it (tracing only) |
| `CustomerId`, `Recipient` | the customer and the derived address `EmailAddressFor(customerId)` |
| `Template`, `Channel` | `NotificationTemplate`; `NotificationChannel.Email` (the only channel) |
| `Status`, `Attempts`, `LastError` | state, attempt count, last failure (truncated) |
| `CreatedOnUtc`, `LastAttemptOnUtc`, `SentOnUtc` | times |
| `MessageId` | `notification-{id:N}@wallet.example`, the same for every attempt |
| `Version` | optimistic-concurrency token, bumped by every change (a column, not `xmin`, so SQLite tests use it too) |

Templates: `Welcome`, `KycRejected`, `ToppedUp`, `TransferSent`, `TransferReceived`, `TransferRejected`,
`WithdrawalCompleted`, `WithdrawalFailed`.

| Template | `DeduplicationKey` |
|---|---|
| `Welcome` | `Welcome:{walletId}` |
| `KycRejected` | `KycRejected:{customerId}:{occurred-on ticks}` |
| `ToppedUp` | `ToppedUp:{topUpId}` |
| `TransferSent`, `TransferReceived`, `TransferRejected` | `{Template}:{transferId}` |
| `WithdrawalCompleted`, `WithdrawalFailed` | `{Template}:{withdrawalId}` |

```mermaid
stateDiagram-v2
    [*] --> Pending: Create
    Pending --> Sending: TryBeginAttempt (Started)
    Sending --> Sent: RecordSent
    Sending --> Failed: RecordFailure
    Failed --> Sending: TryBeginAttempt (Started, retry)
    Sending --> Sending: TryBeginAttempt (Resending, previous attempt unfinished)
    Sent --> Sent: TryBeginAttempt (NotNeeded, nothing changes)
    Sent --> [*]
```

Invariants: a `Sent` notification is never sent again: `TryBeginAttempt` returns `NotNeeded` and changes nothing
(idempotent by state), while `RecordSent` and `RecordFailure` throw `DomainException` on `Sent` and need a started
attempt (`Sending`). `TryBeginAttempt` returns `Resending` when it finds the notification still `Sending`, which
means a previous attempt's outcome is unknown. Two workers racing on one notification: the loser's save fails on
`Version` (or on the unique key, for two inserts) with `ConcurrencyConflictException` before it sends anything, and
the consumer's retry finds the row `Sent`. A worker whose email already went out does not lose that way: if its
`Sent` save conflicts (the other worker found the row `Sending` and began a resend), it reloads the row and
`ConfirmSent` marks it `Sent` from `Sending` or `Failed`, so the email is not sent a third time. The aggregate raises no domain events, on purpose: nothing consumes a
sent email.

## 4. Application layer

- **`NotificationFanOut`** implements `IIntegrationEventHandler<T>` for `CustomerRejectedIntegrationEvent`,
  `WalletOpenedIntegrationEvent`, `WalletToppedUpIntegrationEvent`, `TransferCompletedIntegrationEvent`,
  `TransferRejectedIntegrationEvent`, `WithdrawalCompletedIntegrationEvent` and `WithdrawalFailedIntegrationEvent`.
  It maps each event to one `SendNotificationCommand`, or two for a completed transfer (sender and recipient).
- **`SendNotificationCommand`** (`Reference`, `SourceEventId`, `SourceEventName`, `CustomerId`, `Template`,
  `TemplateData`) returns `SendNotificationOutcome` (`Sent` or `AlreadySent`). Pipeline: Mehedi.Mediator with
  `LoggingBehavior` (from `Mehedi.Application.SharedKernel`) and the local `ValidationBehavior`.
- **`SendNotificationCommandValidator`**: reference non-empty and at most `DeduplicationKey.MaxReferenceLength` (160),
  event name non-empty and at most 200 characters, ids non-empty,
  template a defined enum value, data present, amount not negative.
- **`SendNotificationCommandHandler`**: renders the template (`NotificationTemplates`; amounts in minor units shown as
  `BDT 1,234.50` by `MoneyFormatter`; reason codes turned into plain sentences; HTML values encoded), finds the
  notification by key and switches on `TryBeginAttempt`: `NotNeeded` returns `AlreadySent`, otherwise it records `Sending` (commit), sends over
  `IEmailSender`, then records `Sent` or `Failed` (commit) and rethrows the failure. A resend of an unfinished attempt
  is logged as a warning.
- **`INotificationRepository`** (in the Domain): `FindAsync(DeduplicationKey)`, `AddAsync`, `UpdateAsync`; a stale
  `Version` or a duplicate key becomes `ConcurrencyConflictException`.

## 5. API

Not applicable: Notification has no HTTP API by decision (no client or service calls it; emails are visible in the
message sandbox). The worker serves only `GET /health/live` and `GET /health/ready` (database check).

## 6. Messaging

| Direction | Topic | Events | Notes |
|---|---|---|---|
| Consumes | `wallet.events` | `wallet.opened.v1`, `wallet.topped-up.v1`, `wallet.transfer-completed.v1`, `wallet.transfer-rejected.v1`, `wallet.withdrawal-completed.v1`, `wallet.withdrawal-failed.v1` | other events skipped |
| Consumes | `kyc.customers` | `kyc.customer-rejected.v1` | other events skipped |
| Publishes | `notification.dlq` | the original message plus `dlq-*` headers | after the last attempt |

- Consumer group `notification` (`ConsumerSettings.DefaultGroupId`), also the inbox's consumer name.
- Inbox: Mehedi.EventBus.Outbox `inbox_messages`; an event id already handled is skipped. The handled mark commits in
  the inbox's transaction.
- Ordering: per message key, as published (kept during in-place retries). No cross-event ordering is needed: each
  fact is its own message.
- Dead letters: `notification.dlq` with the `dlq-*` headers of [docs/events.md](../../events.md#dead-letters).
- "Welcome" is sent on `wallet.opened.v1`, not on `kyc.customer-verified.v1`, so a customer receives one email.

## 7. Persistence

PostgreSQL database `notification` (role `notification`), reached through PgBouncer in transaction mode.

| Table | Contents |
|---|---|
| `notifications` | the notifications log: one row per `CustomerNotification`; enums stored as strings; unique index on `DeduplicationKey` (`IX_notifications_DeduplicationKey`), plain indexes on `SourceEventId` and `(CustomerId, CreatedOnUtc)` |
| `inbox_messages` | Mehedi.EventBus.Outbox inbox |

Migrations: `InitialCreate`, `AddNotifications`, `DeduplicateNotificationsByBusinessKey` (adds the key and its unique
index; earlier rows get the key `{Template}:event:{SourceEventId}:{CustomerId}`).

**The notifications log commits on its own.** `NotificationRepository` uses its own `NotificationDbContext` (own
connection, short transactions), not the inbox's transaction. So a rollback of the inbox transaction (for example the
recipient's email of a transfer failed) does not erase the record that the sender's email was sent, and the retry
sends only what is missing.

## 8. Key sequences

### Event to email

```mermaid
sequenceDiagram
    participant K as Kafka (wallet.events)
    participant W as Notification.Worker
    participant I as inbox_messages
    participant F as NotificationFanOut
    participant H as SendNotificationCommandHandler
    participant L as notifications (own context)
    participant S as SMTP (message sandbox)
    K->>W: wallet.topped-up.v1
    W->>I: event id handled?
    I-->>W: no
    W->>F: HandleAsync
    F->>H: SendNotificationCommand (ToppedUp:{topUpId})
    H->>L: FindAsync(key)
    L-->>H: none
    H->>L: AddAsync (Sending, attempts 1), commit
    H->>S: send, Message-ID notification-{id}@wallet.example
    S-->>H: accepted
    H->>L: UpdateAsync (Sent), commit
    W->>I: mark handled, commit
```

### Partial fan-out and retry

```mermaid
sequenceDiagram
    participant W as Worker
    participant H as Handler
    participant L as notifications
    participant S as SMTP
    W->>H: TransferSent:{transferId}
    H->>L: Sending, commit
    H->>S: send
    H->>L: Sent, commit
    W->>H: TransferReceived:{transferId}
    H->>L: Sending, commit
    H->>S: send
    S-->>H: failure
    H->>L: Failed, commit
    H-->>W: throw (inbox transaction rolls back)
    Note over W: retry with backoff
    W->>H: TransferSent:{transferId}
    H->>L: FindAsync: Sent
    H-->>W: AlreadySent (no email)
    W->>H: TransferReceived:{transferId}
    H->>L: Sending (attempts 2), commit
    H->>S: send
    H->>L: Sent, commit
```

## 9. Background processing

The only processing is the Kafka consumer hosted by `Notification.Worker` (Mehedi.EventBus.Kafka consumer, inbox
filter, retries in place). `notification-migrate` (the worker image with `--migrate`) applies the migrations once in compose. No scheduled
jobs.

## 10. Configuration

| Key | Default |
|---|---|
| `ConnectionStrings:NotificationConnection` | required (through PgBouncer; `No Reset On Close=true;Max Auto Prepare=0`) |
| `ConnectionStrings:Kafka` or `Messaging:Kafka:BootstrapServers` | the broker |
| `Messaging:Consumer:Enabled` | `true` (`false` in Testing) |
| `Messaging:Consumer:GroupId` | `notification` |
| `Messaging:Consumer:MaxAttempts` | `5` |
| `Messaging:Consumer:InitialBackoff` / `MaxBackoff` | `00:00:02` / `00:00:30` |
| `Messaging:Consumer:DeadLetterTopic` | `notification.dlq` |
| `Smtp:Host`, `Smtp:Port` | `localhost`, `1025` (Development `11025`; compose `message-sandbox:1025`) |
| `Smtp:Security` | `None` (`StartTlsWhenAvailable`, `StartTls`, `SslOnConnect`) |
| `Smtp:From` | `Wallet <no-reply@wallet.example>` |
| `Smtp:Username`, `Smtp:Password` | unset; the password is a secret (user-secrets or `Smtp__Password`) |
| `Smtp:Timeout` | `00:00:15` per attempt |
| `Database:MigrateOnStartup` | `false` (compose: `notification-migrate`, `--migrate`) |
| `Observability:*`, `OTEL_EXPORTER_OTLP_*` | OTLP export |

The message sandbox can inject SMTP failures with `MESSAGE_SANDBOX_SMTP_FAILURE_RATE` (for example `0.5` or `1`) to
exercise retries and the dead-letter topic.

## 11. Error handling and resilience

- A failed send records `Failed` and throws; the consumer retries in place with exponential backoff (2 s, doubling,
  capped at 30 s), keeping per-key order, and after 5 attempts publishes to `notification.dlq` and moves on.
- Duplicates are absorbed at two levels: the inbox (same event id) and the unique `DeduplicationKey` (same fact under
  a new event id, half-done fan-out). Two consumers racing on one fact: one insert wins, the other hits the unique
  index, fails and on retry finds the row.
- **Crash window, at least once by decision**: `Sending` is committed before the SMTP call. If the process dies after
  the server accepted the message and before `Sent` is committed, the retry sends again with the same `Message-ID`,
  so a deduplicating server or client keeps one copy. The message sandbox does not deduplicate.
- After a successful send, `Sent` is recorded even if the consumer is stopping.
- No `EnableRetryOnFailure`; the write side holds no session state (PgBouncer transaction mode).

## 12. Observability

OpenTelemetry over OTLP (`Observability:*`, service name `notification-worker`): traces from the `Notification` and
`Mehedi.EventBus` activity sources, Npgsql and MailKit's SMTP client, ASP.NET Core (health paths filtered out);
metrics from the `Notification` meter, Npgsql and MailKit. `OrphanClientSpanSampler` drops client spans that would
start a trace of their own (database or HTTP calls outside any consumer span). Logs carry ids and the template only.
The compose overlay `compose.notification.observability.yml` wires it into the observability stack.

## 13. Testing

| Project | What |
|---|---|
| `Notification.Domain.UnitTests` | the aggregate's states and guards, SeedWork, `DomainDependencyTests` |
| `Notification.Application.UnitTests` | templates, `MoneyFormatter`, the fan-out, the send handler and validator (NSubstitute, `FixedTimeProvider`) |
| `Notification.Infrastructure.UnitTests` | migrations up to date with the model, mappings, MIME building, SMTP and consumer settings, observability |
| `Notification.Worker.Tests` | `WebApplicationFactory`: health and the whole consume path with fakes (`InMemoryNotificationRepository`, `RecordingEmailSender`) |
| `Notification.Infrastructure.IntegrationTests` | Testcontainers PostgreSQL, Mailpit and Kafka: real migrations, a failed attempt survives the inbox rollback, the same fact under a new event id is sent once, a crash resend keeps the `Message-ID`, dead-lettering with `dlq-*` headers; `MessageSandboxTests` run only with `NOTIFICATION_TEST_SANDBOX_URL` and `NOTIFICATION_TEST_SANDBOX_SMTP` |

Fast run: `dotnet test Notification.slnx --filter "Category!=Integration&Category!=E2E"`. CI:
`.github/workflows/notification-ci.yml`.

## 14. Known limitations

- Synthetic recipient addresses; no consented contact details, language or opt-outs.
- At-least-once email in the crash window between the SMTP accept and the `Sent` commit.
- Rows written before `DeduplicateNotificationsByBusinessKey` are keyed by event id, so such an old fact arriving
  again under a new event id would be emailed once more.
- Email only; no SMS channel, although the message sandbox offers an SMS endpoint.
- No API for a "my notifications" view.
