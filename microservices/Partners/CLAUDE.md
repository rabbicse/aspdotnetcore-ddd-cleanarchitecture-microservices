# CLAUDE.md: Partners

Loaded when working in this folder; the root `CLAUDE.md` has the shared commands and cross-service rules.
Paths under `docs/`, `devops/` and `microservices/` are from the repository root.

**Partners** (`microservices/Partners/README.md`, design and ADR there): the external partners, faked, so every hop
between components goes through Kafka. Worker only (no API): consumer group `partners` on
`partners.card-charge-requests` and `partners.bank-payment-requests` behind the inbox, answers on
`partners.card-charge-results` / `partners.bank-payment-results` through its own outbox relay, dead letters
`partners.dlq`. Fake card gateway (approves; `DeclineRate`) and fake bank (`FAIL-`/`FLAKY-`/`OK-` beneficiary
prefixes, else `FailureRate`; a "timeout" pays and sends nothing), idempotent per key in database `partners`
(`fake_card.charges` by top-up id, `fake_bank.payments` by payout id); definitive answers are stored and re-sent
under the same stable event id. CI `partners-ci.yml`.

DDD shape (`.claude/skills/kyc-ddd-patterns`): the aggregates decide and return typed results (`BankPayment.Call` →
`BankCall` `Decided`/`Repeated`/`KeyReused`; `CardCharge.Repeat` → `CardRepeat` `Repeated`/`KeyMismatch`), the
handlers only log and answer. The misbehaviour rules are pure domain functions (`FakeBankRules.Decide`,
`FakeCardRules.Declines`; random samples are parameters). Amounts are the `Money` value object (`SeedWork/Money.cs`,
`Create`/`Restore`, EF complex property on the same `amount`/`currency` columns); validators reuse
`Money.IsCurrencyCode`. Both aggregates carry a `Version` they bump (`version` column, `IsConcurrencyToken`); the unit
of work turns a stale version or a duplicate insert into `ConcurrencyConflictException`, which the consumer retries.
