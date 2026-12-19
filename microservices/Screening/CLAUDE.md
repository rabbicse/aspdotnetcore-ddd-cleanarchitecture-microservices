# CLAUDE.md: Screening

Loaded when working in this folder; the root `CLAUDE.md` has the shared commands and cross-service rules.
Paths under `docs/`, `devops/` and `microservices/` are from the repository root.

**Screening**: screens names from `kyc.customer-created/updated.v1` against a fictional sanctions list and transfers from
`screening.requests` (over 50,000 BDT, recipient flagged, sender flagged); results on `screening.results`; read API
`GET /api/screenings` (`screening:read`). Stores the normalised name only; Screening.API's `ScreenedNamePurgeService` erases it (NULL) 30 days after the check (`NameRetention:*`), and the worker at once on `kyc.customer-deleted.v1` (`ForgetCustomerNameCommand`). No `screening:review` (not granted). One check
per customer details version (KYC `occurred-on`); result `event-id` = `screeningId`; a repeated transfer request
re-sends the stored result. The list is table `sanctions_entries` (demo seed; admin API `/api/sanctions`,
`screening:admin`, idempotent POST); names are matched via `ISanctionsMatcher` on Elasticsearch (candidates) and the
domain's `SanctionsMatchRule` (decision: one typo in words of 6+ letters, score >= 0.9). Debezium (Kafka Connect,
`devops/debezium`, role `screening_cdc`, straight to postgres:5432) streams the table and `screening_checks` to the
internal topics `screening.cdc.*` (not events; never consumed by other services); Screening.Worker indexes them with
the LSN as external version. Customer screening throws (consumer retries) while the index is behind or ES is down:
never a false "cleared". Search: `GET /api/screenings/search`, `GET /api/sanctions/search`.
