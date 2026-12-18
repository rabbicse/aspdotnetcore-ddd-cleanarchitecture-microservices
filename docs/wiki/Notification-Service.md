# Notification Service

Tells customers what happened to their onboarding and their money, by email. A consumer only: no API. C# on .NET 10.

- **Code and docs:** [microservices/Notification](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tree/master/microservices/Notification) ·
  [README](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/microservices/Notification/README.md) ·
  [message sandbox](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/tools/message-sandbox/README.md)
- **Host:** Notification.Worker only (overlay `notification`, with the message sandbox: UI/API `:18099`, SMTP `:11025`)
- **Patterns:** fan-out consumer, idempotent inbox, retries with backoff, dead-letter topic
- **Owns:** the notifications log (table `notifications`, database `notification`)

## What it does

- Emails on all six `wallet.*` events and on `kyc.customer-rejected.v1`: welcome, rejected, topped up, transfer
  sent / received / rejected, withdrawal completed / failed.
- Sends over SMTP (MailKit) to `customer-{customerId}@wallet.example`: it never receives a name or an email address.
- The clients show a customer's messages through the sandbox's API (`GET /api/messages?to=`).

## Never twice

- The log is keyed by a **business key** (template + wallet / top-up / transfer / withdrawal id), not by the event id,
  so a sent email is never re-sent, even under a new event id.
- The log commits outside the inbox transaction; `Sending` is recorded before SMTP, so a crash in that window is at
  least once, with a stable `Message-ID`.

## Events

- **Consumes:** `wallet.events`, `kyc.customers` (rejected only)
- **Produces:** nothing but dead letters on `notification.dlq`

```bash
cd microservices/Notification && dotnet test Notification.slnx
```
