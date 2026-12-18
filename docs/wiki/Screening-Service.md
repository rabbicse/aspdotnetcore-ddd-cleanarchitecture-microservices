# Screening Service

The AML check: screens customers' names against a **fictional** sanctions list and screens transfers on Wallet's
request. C# on .NET 10.

- **Code and docs:** [microservices/Screening](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/tree/master/microservices/Screening) ·
  [README](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/microservices/Screening/README.md)
- **Hosts:** Screening.API (`:18082`, overlay `screening`) and Screening.Worker
- **Patterns:** choreography participant, request/reply over Kafka, a tiny rules engine, CDC (Debezium) into a search
  index next to the outbox
- **Owns:** `ScreeningCheck`, `SanctionsEntry` (database `screening`)

## What it does

- **Onboarding (cases 1–2):** `kyc.customer-created/updated.v1` → match the normalised name → `screening.customer-cleared.v1`
  or `-flagged.v1` (`sanctions-match`). One check per customer details version (KYC's `occurred-on`).
- **Transfers (cases 4–5):** `wallet.transfer-screening-requested.v1` → rules in order → `screening.transfer-cleared.v1`
  or `-flagged.v1`:
  - `amount-over-limit`: over 50,000 BDT
  - `recipient-flagged`, then `sender-flagged`: the party's latest customer check is flagged
- A transfer is screened once: a repeated request re-sends the stored result (`event-id` = `screeningId`).
- A flag carries a reason code, never the matched entry or name.

## Sanctions matching and CDC

- The list is table `sanctions_entries` (demo seed), managed through `/api/sanctions` (`screening:admin`, idempotent
  `POST`).
- Candidates come from Elasticsearch (`ISanctionsMatcher`); the domain's `SanctionsMatchRule` decides: one typo in
  words of 6+ letters, score >= 0.9.
- Debezium (Kafka Connect, role `screening_cdc`) streams `sanctions_entries` and `screening_checks` to the internal
  topics `screening.cdc.*`; Screening.Worker indexes them with the LSN as external version.
- CDC topics are **not events**: no other service reads them.
- While the index is behind or Elasticsearch is down, customer screening throws and the consumer retries: never a
  false "cleared".

## Personal data

- Stores the normalised name only; `ScreenedNamePurgeService` erases it 30 days after the check (`NameRetention:*`).
- Read APIs never return the name: `GET /api/screenings`, `/api/screenings/search` (`screening:read`).

## Events

- **Consumes:** `kyc.customers` (created, updated), `screening.requests`
- **Produces:** `screening.results` (keyed by customer id or transfer id); dead letters `screening.dlq`

Open items (deleted-customer erasure, a real list import): README, "Not done yet".

```bash
cd microservices/Screening && dotnet test Screening.slnx
```
