# Message sandbox

A fake email and SMS provider for local and test environments. It accepts **every** email over SMTP and every SMS
over a small HTTP endpoint, keeps them, and shows them in an inbox page and a JSON API. Nothing is ever delivered to a
real person.

It is written in **Go**, like the [Audit service](../../microservices/Audit/README.md), and follows the same house
style (one static binary, distroless image, `go test` + `-tags integration` with Testcontainers).

| | |
|---|---|
| SMTP | `:1025`, plain; any `AUTH PLAIN` / `AUTH LOGIN` credentials are accepted; `STARTTLS` only when a certificate is configured |
| SMS | `POST /sms/send` with `{"to": "...", "text": "...", "from": "..."}` (`from` optional) |
| Inbox page | `GET /` (server-rendered, no JavaScript; refreshes every 10 s) |
| JSON API | `GET /api/messages`, `GET /api/messages/{id}`, `DELETE /api/messages` |
| Health | `GET /healthz`; the container runs `/message-sandbox healthcheck` |
| Storage | in memory by default (bounded); PostgreSQL when `SANDBOX_POSTGRES_DSN` is set |

## Who uses it

**Notification** (`microservices/Notification`) sends every customer email here over SMTP. Events carry no personal
data, so Notification addresses each customer as `customer-{customerId}@wallet.example`; the web and Flutter clients
show a customer's messages by asking the API for that address:

```bash
curl 'http://localhost:18099/api/messages?to=customer-6b1d2c8e-0f4a-4c3e-9a51-2f7d1e0b9c44@wallet.example&channel=email'
```

The SMS endpoint is generic (`to` + `text`), ready for a service that sends codes or alerts by SMS.

## In compose

The `notification` overlay (`devops/compose/compose.notification.yml`) runs it as `message-sandbox`:

| From | Inbox page and API | SMTP |
|---|---|---|
| your machine | <http://localhost:18099> | `localhost:11025` |
| containers on the compose network | `http://message-sandbox:8080` | `message-sandbox:1025` |

The host ports are bound to `127.0.0.1` only (`MESSAGE_SANDBOX_HTTP_PORT`, `MESSAGE_SANDBOX_SMTP_PORT` change them).
The overlay passes the chaos settings through from `MESSAGE_SANDBOX_SMTP_DELAY` and `MESSAGE_SANDBOX_SMTP_FAILURE_RATE`
(off by default).

## HTTP API

```text
GET    /api/messages?to=&channel=&limit=   newest first; to = any recipient (case-insensitive); channel = email | sms;
                                           limit 1-500, default 50
GET    /api/messages/{id}                  one message, 404 if unknown
DELETE /api/messages                       delete everything (204)
POST   /sms/send                           store an SMS (201 with the message; 400 when to or text is empty)
GET    /healthz                            200, or 503 when the PostgreSQL store is unreachable
```

A message:

```json
{
  "id": "5f0c0a8e3b0d4c51a2f1d7a6c4e9b801",
  "channel": "email",
  "from": "Wallet <no-reply@wallet.example>",
  "to": ["customer-6b1d2c8e-0f4a-4c3e-9a51-2f7d1e0b9c44@wallet.example"],
  "subject": "You added BDT 1,250.00 to your wallet",
  "text": "Hello,\r\n\r\nBDT 1,250.00 was added to your wallet.\r\n...",
  "html": "<!DOCTYPE html>\n<html lang=\"en\">...<p>BDT 1,250.00 was added to your wallet.</p>...",
  "receivedOn": "2026-12-16T09:30:00Z"
}
```

Lists come as `{"items": [...]}`; errors are RFC 9457 problem details (`application/problem+json`).

**CORS:** browsers may call `GET /api/*` from the origins in `SANDBOX_CORS_ORIGINS` (default the web app,
`http://localhost:13080`). Nothing else is allowed cross-origin.

### What is kept of an email

The SMTP envelope's `RCPT TO` addresses are the recipients. From the message itself: the `From` header (or the
envelope sender), the subject (RFC 2047 encoded words decoded) and the first `text/plain` and first `text/html` part,
found through nested `multipart/alternative` and `multipart/mixed`, decoded from base64 or quoted-printable (UTF-8,
US-ASCII and ISO-8859-1). Attachments are dropped. Messages up to 10 MiB are accepted.

The inbox page shows an email's HTML only inside a sandboxed `<iframe>` (no scripts, no same origin) under a strict
Content-Security-Policy, so a message can never run code in the page.

## Chaos: make sending fail on purpose

To watch Notification's retries and its dead-letter topic at work, make the SMTP server slow or unreliable:

| Variable | Effect |
|---|---|
| `SANDBOX_SMTP_DELAY` | wait this long (`500ms`, `2s`, at most `5m`) before answering each message |
| `SANDBOX_SMTP_FAILURE_RATE` | refuse this share of messages (`0` to `1`) with `451 4.3.0`, a transient error a sender should retry |

With `SANDBOX_SMTP_FAILURE_RATE=0.5`, about half the sends fail and Notification retries them with backoff; with `1`,
every attempt fails and the event ends up in `notification.dlq`. A refused message is not stored.

## Configuration

Every setting has a default; the sandbox needs no configuration and holds no secrets.

| Variable | Default | |
|---|---|---|
| `SANDBOX_HTTP_ADDR` | `:8080` | inbox page, API, SMS endpoint, `/healthz` |
| `SANDBOX_SMTP_ADDR` | `:1025` | SMTP |
| `SANDBOX_SMTP_HOSTNAME` | `message-sandbox` | name in the SMTP greeting |
| `SANDBOX_POSTGRES_DSN` | empty (memory) | e.g. `postgres://sandbox:...@postgres:5432/sandbox`; give it a database of its own. It creates table `sandbox_messages` |
| `SANDBOX_MAX_MESSAGES` | `1000` | memory store only: the oldest messages are evicted beyond this |
| `SANDBOX_SMTP_DELAY` | `0s` | chaos, see above |
| `SANDBOX_SMTP_FAILURE_RATE` | `0` | chaos, see above |
| `SANDBOX_CORS_ORIGINS` | `http://localhost:13080` | comma-separated |
| `SANDBOX_TLS_CERT_FILE`, `SANDBOX_TLS_KEY_FILE` | empty | both set: `STARTTLS` is offered (never required) |
| `SANDBOX_LOG_LEVEL` | `info` | `debug` also logs SMTP protocol errors |

Logs are JSON on stdout. They carry message ids and recipient counts, never subjects or bodies.

## Layout

Hexagonal: the domain and the use cases know nothing about SMTP, HTTP or storage.

```text
tools/message-sandbox/
├── cmd/message-sandbox/        main: config, listeners, "healthcheck" subcommand
├── internal/domain/            Message, Channel, Filter and their rules
├── internal/app/               use cases (ReceiveEmail, SendSMS, List, Get, Clear), the Store port, Chaos
├── internal/adapters/
│   ├── smtp/                   SMTP server (github.com/emersion/go-smtp) and MIME decoding
│   ├── http/                   JSON API, SMS endpoint, inbox page (html/template, embedded)
│   └── store/{memory,postgres}/
├── internal/config/            SANDBOX_* variables
├── internal/platform/          logging, retries, HTTP serving, health check
└── internal/sandbox/           wiring: runs SMTP + HTTP together
```

## Build and test

Run from `tools/message-sandbox` (or use the `Makefile`: `make test`, `make integration`, `make lint`, `make docker`, `make run`):

```bash
go test ./...                              # unit tests, no Docker
go test -tags integration ./...            # end to end (SMTP + HTTP in-process) and the PostgreSQL store (Testcontainers)
go run ./cmd/message-sandbox               # SMTP on :1025, http://localhost:8080
docker build -t message-sandbox:local .
```

CI: [`.github/workflows/message-sandbox-ci.yml`](../../.github/workflows/message-sandbox-ci.yml).
