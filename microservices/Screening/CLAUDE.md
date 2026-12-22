# CLAUDE.md: Screening

Loaded when working in this folder; the root `CLAUDE.md` has the shared commands and cross-service rules.
Paths under `docs/`, `devops/` and `microservices/` are from the repository root.

**Screening**: screens names from `kyc.customer-created/updated.v1` against a fictional sanctions list and transfers from
`screening.requests` (over 50,000 BDT, recipient flagged, sender flagged); results on `screening.results`; read API
`GET /api/screenings` (`screening:read`). Stores the normalised name only; Screening.API's `ScreenedNamePurgeService` erases it (NULL) 30 days after the check (`NameRetention:*`): it loads due checks in batches (`IScreeningCheckRepository.ListHoldingNameScreenedBeforeAsync`, partial index) and calls `ScreeningCheck.ForgetNameIfDue` (`NameRetentionPolicy.IsDue` is the one decision; a test checks the SQL filter against it), and the worker erases at once on `kyc.customer-deleted.v1` (`ForgetCustomerNameCommand`). `screened_name` is the check's concurrency token (erasing it is the only change a check gets), so two replicas or the purge racing a deletion never write a name twice (`ConcurrencyConflictException`, the loser reloads or the consumer retries). No `screening:review` (not granted). One check
per customer details version (KYC `occurred-on`); result `event-id` = `screeningId`; a repeated transfer request
re-sends the stored result. The list is table `sanctions_entries` (demo seed; admin API `/api/sanctions`,
`screening:admin`, idempotent POST); names are matched via `ISanctionsMatcher` on Elasticsearch (candidates) and the
domain's `SanctionsMatchRule` (decision: one typo in words of 6+ letters, score >= 0.9). Debezium (Kafka Connect,
`devops/debezium`, role `screening_cdc`, straight to postgres:5432) streams the table and `screening_checks` to the
internal topics `screening.cdc.*` (not events; never consumed by other services); Screening.Worker indexes them with
the LSN as external version. Customer screening throws (consumer retries) while the index is behind or ES is down:
never a false "cleared". Search: `GET /api/screenings/search`, `GET /api/sanctions/search`.
`ConnectionStrings:Elasticsearch` takes one URL or several, comma separated (a node pool that fails over; the ha
overlay lists three nodes); `Search:NumberOfReplicas` (default 0, 1 under ha) is set on both indices at creation and
re-applied to existing ones at startup. Under ha two Kafka Connect workers share the connector (`compose.screening.ha.yml`).

Domain shape (rules: `.claude/skills/kyc-ddd-patterns`): aggregate write ports live next to their aggregates
(`Domain/ScreeningChecks/IScreeningCheckRepository`, `Domain/Sanctions/ISanctionsEntryRepository`) and return aggregates
only; DTO reads, lists and the sanctions fingerprint are Application read ports (`IScreeningCheckReader`,
`ISanctionsEntryReader`, `IScreeningCheckSearch`, `ISanctionsMatcher`). `ConcurrencyConflictException` is in Domain SeedWork.
Transfers are decided by `TransferScreeningPolicy.Evaluate(Money, latestSenderCheck, latestRecipientCheck)`, applied
inside `ScreeningCheck.ScreenTransfer` (a flagged party = latest customer check flagged; never screened = not flagged);
the amount is the `Money` value object (positive minor units, BDT only), stored as the `amount`/`currency` columns.
The sanctions name rule is `SanctionsEntry.IsListedName`, which the validator calls. Reason codes are still string
constants (`ReasonCodes`); splitting `ScreeningCheck` into customer and transfer aggregates is a known follow-up.
