# Partners Service

The outside world, faked: the card network Wallet charges for a top-up and the bank Payout pays withdrawals out to.
C# on .NET 10, worker only (no HTTP API).

- **Code and docs:** [microservices/Partners](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tree/master/microservices/Partners) ·
  [README](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/microservices/Partners/README.md)
- **Host:** Partners.Worker (overlay `partners`, part of `all` and pulled in by `wallet` and `payout`): the consumers,
  its own outbox relay and the migrations; `/health/*` only
- **Patterns:** an unreliable partner behind asynchronous request/result messaging; idempotency keys honoured by the
  partner; stable event ids, so a re-sent answer is the same event
- **Owns:** `CardCharge` (`fake_card.charges`), `BankPayment` (`fake_bank.payments`) in database `partners`

## How it answers

- **Card gateway:** approves every charge unless `Partners:CardGateway:DeclineRate` is set. The first request for a
  top-up id decides; the same id again re-sends the stored answer; another amount or currency for a known id is
  declined `idempotency-key-mismatch`.
- **Bank:** `FAIL-` is always declined (`account-closed`), `FLAKY-` is unavailable twice and then accepted, `OK-` is
  always accepted; anything else fails at `Partners:Bank:FailureRate` (0.2): a decline, a 503, or a **lost answer**
  (the bank pays and stores it but sends nothing, so Payout's next attempt with the same key gets the acceptance).
  The first definitive answer for a payout id is re-sent for every later attempt. The beneficiary reference is read
  for its prefix only, never stored or logged.

## Events

- **Consumes** (group `partners`, behind the inbox): `partners.card-charge-requests`
  (`wallet.card-charge-requested.v1`, key topUpId), `partners.bank-payment-requests`
  (`payout.bank-payment-requested.v1`, key payoutId)
- **Produces:** `partners.card-charge-results` (`partners.card-charge-approved.v1`, `-declined.v1`),
  `partners.bank-payment-results` (`partners.bank-payment-accepted.v1`, `-declined.v1`, `-unavailable.v1`)
- Dead letters: `partners.dlq`

```bash
cd microservices/Partners && dotnet test Partners.slnx --filter "Category!=Integration&Category!=E2E"
```
