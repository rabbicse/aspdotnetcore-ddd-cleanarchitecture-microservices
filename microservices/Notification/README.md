# Notification service

Tells customers what happened to their onboarding and their money. A consumer only: it turns the events customers care
about into emails, sends them over SMTP to the [message sandbox](../../tools/message-sandbox/README.md) in compose, and
records every message it sends. It never receives personal data.

Pattern it teaches: **consumer only: fan-out, idempotent inbox, retries with backoff, dead-letter topic.**

Owns: the `Notification` aggregate (class `CustomerNotification`, table `notifications`): one per message, keyed by
a business key (the template and the fact it tells about), not by the Kafka event id. See [Idempotency](#idempotency).

## Core cases

Numbers refer to the core cases in the [wallet design](../../docs/wallet/README.md#core-cases).

| Case | Event (topic) | Who is told | Template | Subject (example) |
|---|---|---|---|---|
| 1 | `wallet.opened.v1` (`wallet.events`) | the customer | `Welcome` | Welcome: your wallet is open |
| 2 | `kyc.customer-rejected.v1` (`kyc.customers`) | the customer | `KycRejected` | We could not verify your identity |
| 3 | `wallet.topped-up.v1` | the customer | `ToppedUp` | You added BDT 500.00 to your wallet |
| 4 | `wallet.transfer-completed.v1` | the sender **and** the recipient | `TransferSent`, `TransferReceived` | You sent BDT 250.00 / You received BDT 250.00 |
| 5 | `wallet.transfer-rejected.v1` | the sender | `TransferRejected` | Your transfer of BDT 250.00 was not sent |
| 6 | `wallet.withdrawal-completed.v1` | the customer | `WithdrawalCompleted` | Your withdrawal of BDT 1,000.00 was paid out |
| 6 | `wallet.withdrawal-failed.v1` | the customer | `WithdrawalFailed` | Your withdrawal of BDT 1,000.00 failed |

"Welcome" is sent on `wallet.opened.v1`, not on `kyc.customer-verified.v1`, so a customer gets one email. Other events
on the two topics are skipped.

Every email has a plain-text body and the same content as simple HTML (`multipart/alternative`). Amounts arrive in
minor units (poisha, 1 BDT = 100) and are shown with two decimals and grouping, `BDT 1,234.50`, by integer arithmetic.
Reason codes are turned into plain words (`amount-over-limit` → "the amount is over the transfer limit"); an unknown
code gets a generic sentence. Templates are plain C# (`NotificationTemplates`), so the compiler checks every value
they use, and every value is HTML-encoded in the HTML body.

## Recipients: no personal data

Events carry ids, amounts, codes and times only (docs/events.md). Notification therefore sends to a **synthetic
address derived from the customer id**: `customer-{customerId}@wallet.example` (`wallet.example` is reserved for
examples, RFC 2606). The web and Flutter clients show a customer's messages by asking the sandbox for that address
(`GET http://localhost:18099/api/messages?to=customer-{id}@wallet.example`).

**Contact lookup is out of scope.** A real system would keep each customer's consented contact details (email, phone,
language, opt-outs) in Notification itself, fed by an event or a call that is allowed to carry them, and would never
derive an address. Nothing in this service logs an address or a message body: logs carry ids and the template only.

## How a message is handled

```text
wallet.events ─┐                        ┌─ inbox: already handled? ── yes ──▶ skip
kyc.customers ─┴─▶ consumer "notification" ─┤
                                        └─ no ─▶ NotificationFanOut ──▶ SendNotificationCommand (1, or 2 for a transfer)
                                                    │
                                                    ├─ key already Sent in the notifications log? ──▶ skip that one
                                                    ├─ record Sending (attempts+1) ─▶ SMTP send ─▶ record Sent  (each commits at once)
                                                    └─ send failed ─▶ record Failed ─▶ throw
                                                                         │
                       consumer retries with backoff (2 s, 4 s, 8 s, ...), 5 attempts, then ──▶ notification.dlq
```

1. Notification.Worker runs consumer group `notification` on `wallet.events` and `kyc.customers`, behind the
   **idempotent inbox** (`inbox_messages`, Mehedi.EventBus.Outbox): an event whose id was already handled is skipped,
   and the handled mark commits in the same transaction as the handler's work.
2. `NotificationFanOut` maps the event to the messages it causes and sends each with `SendNotificationCommand`
   (Mehedi.Mediator; logging and validation behaviors).
3. `SendNotificationCommandHandler` renders the template, looks the message up in the **notifications log** by its
   deduplication key (or creates it), and asks the aggregate whether an attempt is needed (`TryBeginAttempt`: already
   `Sent` is `NotNeeded` and skipped); otherwise it records the attempt (`Sending`, attempts + 1) before the SMTP call, sends it with MailKit under the notification's stable `Message-ID`, and records `Sent`, or records
   the failure (`Failed`, last error) and rethrows.
4. A failed send fails the message. The Kafka consumer retries it in place with exponential backoff (per-key order is
   kept); after the last attempt it publishes it to **`notification.dlq`** with the `dlq-*` headers of
   [docs/events.md](../../docs/events.md#dead-letters) and moves on. The notification stays `Failed` in the log, with
   every attempt counted.

### Why the notifications log commits on its own

The inbox makes the *event* idempotent, but an email cannot be rolled back. If the notifications log were written in
the inbox's transaction, a transfer whose recipient email fails would roll back the sender's "sent" record too, and the
retry would email the sender again. So `NotificationRepository` writes through a `NotificationDbContext` of its own
(its own connection and short transaction, still through PgBouncer in transaction mode): `Sending` and `Sent` survive
the rollback, and the retry sends only what is missing.

## Idempotency

Kafka delivers at least once, and the inbox only drops a redelivered *event id*. **A sent email is never re-sent**
because the notifications log is keyed by the **business fact**, not the event id. The key is a value object of the
domain (`DeduplicationKey.Create(template, reference)`), and a notification takes its template from its key, so the two
cannot disagree:

| Template | `DeduplicationKey` |
|---|---|
| `Welcome` | `Welcome:{walletId}` |
| `KycRejected` | `KycRejected:{customerId}:{occurred-on ticks}` (the event carries only the customer; a later rejection after new details is a new message) |
| `ToppedUp` | `ToppedUp:{topUpId}` |
| `TransferSent`, `TransferReceived` | `TransferSent:{transferId}`, `TransferReceived:{transferId}` |
| `TransferRejected` | `TransferRejected:{transferId}` |
| `WithdrawalCompleted`, `WithdrawalFailed` | `WithdrawalCompleted:{withdrawalId}`, `WithdrawalFailed:{withdrawalId}` |

The key is unique in `notifications` (`IX_notifications_DeduplicationKey`), so:

- **Same event id again:** skipped by the inbox.
- **Same fact under a new event id** (Wallet staging it twice, a replay): it passes the inbox, finds its key `Sent`
  and is acknowledged without an email.
- **Half-done fan-out** (the sender's email went out, the recipient's failed): the retry skips the sender's key.
- **Two consumers racing on one fact:** one inserts the key, the other hits the unique index and fails (a
  concurrency conflict); its retry finds the row.
- **Two consumers retrying one failed notification at once:** each row has a `Version` the aggregate bumps on every
  change, the optimistic-concurrency token. Only the first records `Sending`; the other gets a conflict *before* it
  sends, rethrows, and the consumer's retry finds the notification `Sent` (a `Version` column rather than PostgreSQL's
  `xmin`, so the same token works on SQLite in the tests).

Out-of-order delivery does not matter here: each fact is its own message, and nothing depends on the order of two.

**The crash window, by decision at least once.** Every attempt is committed as `Sending` *before* the SMTP call and as
`Sent` (or `Failed`) after it. If the mail server accepted the message and the process died before `Sent` was
committed, the retry finds the notification still `Sending`: the outcome is unknown. It sends again (logged as a
warning), because missing "your withdrawal failed" is worse than reading it twice. The duplicate is made harmless where
possible: every attempt of one notification carries the same **`Message-ID`** (`notification-{notificationId}@wallet.example`),
so a mail server or client that deduplicates by `Message-ID` keeps one copy (the integration tests run Mailpit with
`MP_IGNORE_DUPLICATE_IDS` and see one). The message sandbox does not deduplicate. Only SMTP with idempotency keys could
close the window completely.

Migration `DeduplicateNotificationsByBusinessKey` adds the column and the unique index, keeps `SourceEventId` as a
plain index (tracing), and gives rows written before it the old identity (`{Template}:event:{SourceEventId}:{CustomerId}`):
their facts' ids were never stored, so a fact from before the migration that arrives again under a new event id would
be sent once more.

Notification has no HTTP API, so there is no `Idempotency-Key` to handle.

## Topics

Produces:

| Topic | Key | Events |
|---|---|---|
| `notification.dlq` | the original key | the original message plus the last error, after the last attempt |

Consumes:

| Topic | Events |
|---|---|
| `wallet.events` | all six `wallet.*` events above |
| `kyc.customers` | `kyc.customer-rejected.v1` |

Its own PostgreSQL database (`notification`); no HTTP calls to other services.

## Hosts

**One host, one image (`--target worker`). There is no Notification.API, by decision:** Notification is a consumer
only. No client and no service calls it (Kafka is the only link between services, and clients call only KYC and
Wallet), and the emails it sends are visible in the message sandbox, whose API the clients read. Add an API later if a
"my notifications" view backed by the notifications log is wanted.

- **Notification.Worker**: runs the Kafka consumer. It is a web host only so it can answer `/health/live` and
  `/health/ready` (database check).

## Configuration

| Setting | Default | |
|---|---|---|
| `ConnectionStrings:NotificationConnection` | (required) | database `notification` through PgBouncer: add `No Reset On Close=true;Max Auto Prepare=0` |
| `ConnectionStrings:Kafka` or `Messaging:Kafka:BootstrapServers` | | the broker |
| `Messaging:Consumer:GroupId` | `notification` | also the inbox's consumer name |
| `Messaging:Consumer:MaxAttempts` | `5` | attempts per message before `notification.dlq` |
| `Messaging:Consumer:InitialBackoff` / `MaxBackoff` | `00:00:02` / `00:00:30` | doubles each attempt |
| `Messaging:Consumer:DeadLetterTopic` | `notification.dlq` | |
| `Smtp:Host`, `Smtp:Port` | `localhost`, `1025` (Development: `11025`) | compose: `message-sandbox:1025` |
| `Smtp:Security` | `None` | `None`, `StartTlsWhenAvailable`, `StartTls`, `SslOnConnect` |
| `Smtp:From` | `Wallet <no-reply@wallet.example>` | |
| `Smtp:Username`, `Smtp:Password` | unset | authenticate only when set; the password is a secret (user-secrets or `Smtp__Password`) |
| `Smtp:Timeout` | `00:00:15` | connect + send + quit, per attempt |
| `Database:MigrateOnStartup` | `false` | Compose migrates once in `notification-migrate` (`--migrate`) |

In compose (overlay `notification`, `devops/compose/compose.notification.yml`), the worker sends to the sandbox at
`message-sandbox:1025`; open <http://localhost:18099> to read what it sent. To watch the retries and the dead-letter
topic, start the stack with `MESSAGE_SANDBOX_SMTP_FAILURE_RATE=0.5` (some sends fail, then succeed on a retry) or `1`
(every attempt fails, and the event ends up in `notification.dlq`).

## Layout

The slim KYC layout (see `microservices/KYC`): dependencies point inward,
`Notification.Worker → Notification.Infrastructure → Notification.Application → Notification.Domain`.

```text
Notification/
├── Notification.slnx, global.json, Directory.*.props, Dockerfile, .dockerignore, README.md
├── src/
│   ├── Core/Notification.Domain/                   # CustomerNotification (the Notification aggregate), DeduplicationKey,
│   │                                               # template, status, INotificationRepository (the port)
│   ├── Application/Notification.Application/
│   │   ├── Abstractions/Email/                     # IEmailSender port
│   │   ├── IntegrationEvents/Consumed/             # consumed event copies, NotificationFanOut (the handlers)
│   │   └── UseCases/Notifications/                 # SendNotificationCommand (+ handler, validator),
│   │                                               # Templates (NotificationTemplates, MoneyFormatter)
│   ├── Infrastructures/Notification.Infrastructure/
│   │   ├── Email/                                  # MailKit SmtpEmailSender, SmtpOptions, MimeMessageFactory
│   │   ├── Messaging/                              # consumer settings (group, topics, notification.dlq)
│   │   ├── Persistence/                            # NotificationDbContext, notifications + inbox, migrations,
│   │   │                                           # NotificationRepository (own context, commits at once)
│   │   └── Observability/                          # OpenTelemetry over OTLP
│   └── Presentation/Notification.Worker/           # Kafka consumer behind the inbox; /health/* only
└── tests/
    ├── Notification.Domain.UnitTests/              # the aggregate, SeedWork, DomainDependencyTests
    ├── Notification.Application.UnitTests/         # templates, money, the send use case, the fan-out (NSubstitute, fixed clock)
    ├── Notification.Infrastructure.UnitTests/      # migrations up to date, mappings, MIME, SMTP settings, consumer settings
    ├── Notification.Worker.Tests/                  # WebApplicationFactory: health, the whole consume path with fakes
    └── Notification.Infrastructure.IntegrationTests/  # Testcontainers: PostgreSQL + Mailpit + Kafka (dead letters)
```

## Build and test

Run from `microservices/Notification`:

```bash
dotnet build Notification.slnx
dotnet test  Notification.slnx --filter "Category!=Integration&Category!=E2E"   # fast, no Docker
dotnet test  tests/Notification.Infrastructure.IntegrationTests                 # Testcontainers: needs Docker
dotnet run --project src/Presentation/Notification.Worker                       # http://localhost:5286/health/live

# also send through a running message sandbox (skipped unless both are set)
NOTIFICATION_TEST_SANDBOX_URL=http://localhost:18099 NOTIFICATION_TEST_SANDBOX_SMTP=localhost:11025 \
  dotnet test tests/Notification.Infrastructure.IntegrationTests --filter "FullyQualifiedName~MessageSandboxTests"

# every model change needs a migration
dotnet ef migrations add <Name> --project src/Infrastructures/Notification.Infrastructure \
  --startup-project src/Presentation/Notification.Worker --output-dir Persistence/Migrations
docker build -t notification-worker --target worker .
```

The integration tests run the real migrations on PostgreSQL, send through Mailpit (a real SMTP server with an HTTP API)
and check what arrived, prove that a failed attempt survives the inbox's rollback and that the retry sends once, that
the same fact under a new event id is emailed once, that a crash after the send resends with the same `Message-ID`, and run
the real Kafka consumer with the mail server down until the message lands in `notification.dlq` with its `dlq-*`
headers. Images can be overridden with `NOTIFICATION_TEST_POSTGRES_IMAGE`, `NOTIFICATION_TEST_MAILPIT_IMAGE` and
`NOTIFICATION_TEST_KAFKA_IMAGE`.

Package versions live only in `Directory.Packages.props` (central package management) and match KYC's; MailKit 5.1.0
sends the email. Mehedi.Mediator, never MediatR; no Hangfire. CI:
[`.github/workflows/notification-ci.yml`](../../.github/workflows/notification-ci.yml).
