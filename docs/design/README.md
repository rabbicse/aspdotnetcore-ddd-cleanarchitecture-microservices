# Design documents

The software design set of the Digital Wallet System, arranged by SDLC phase: requirements, high-level design,
detailed design per service, C4 diagrams, data, interfaces, security, testing, deployment and operations.

The set describes the system as it is built. It is written from the code and the existing documentation; where it
and the code disagree, the code wins. It does not repeat what the existing documents already cover in depth: each
phase below links to them. Things that are not built are marked as such.

## Documents by SDLC phase

| Phase | Design set | Existing documents that already cover parts of it |
|---|---|---|
| Requirements | [01 Software requirements specification](01-requirements.md) | [Wallet storyline and the six core cases](../wallet/README.md), [Manual 1: overview](../manual/01-overview.md) |
| Architecture (high-level design) | [02 High-level design](02-high-level-design.md), [04 C4 diagrams](04-c4/README.md) (context, container, deployment) | [Manual 2: architecture](../manual/02-architecture.md), [System design diagrams](../system-design/README.md) (including the [system landscape](../system-design/system-landscape.svg)), [Wiki: architecture overview](../wiki/Architecture-Overview.md), [KYC ADRs 0001-0006](#architecture-decision-records) |
| Detailed design (low-level design) | [03 Low-level design](03-low-level-design/README.md): [KYC](03-low-level-design/kyc.md), [Wallet](03-low-level-design/wallet.md), [Screening](03-low-level-design/screening.md), [Payout](03-low-level-design/payout.md), [Notification](03-low-level-design/notification.md), [Accounting](03-low-level-design/accounting.md), [Gateway](03-low-level-design/gateway.md), [Audit](03-low-level-design/audit.md), [Analytics](03-low-level-design/analytics.md), [Realtime](03-low-level-design/realtime.md); C4 component diagrams for [KYC](04-c4/c4-component-kyc.svg) and [Wallet](04-c4/c4-component-wallet.svg) | [Manual 3: the services](../manual/03-services.md), [KYC architecture](../../microservices/KYC/docs/architecture.md), the service READMEs (below), [Wiki: domain model](../wiki/Domain-Model.md), [Wiki: CQRS and read models](../wiki/CQRS-and-Read-Models.md) |
| Data design | [05 Data design](05-data-design.md) with the ERDs in [05-data/](05-data/); [11 PostgreSQL sharding plan](11-postgres-sharding-plan.md) (not built) | [Wallet database ERD](../wallet/diagrams/wallet-erd.html), [KYC architecture: data stores](../../microservices/KYC/docs/architecture.md#data-stores), [Manual 2.11: data stores](../manual/02-architecture.md#211-data-stores) |
| Interface design | [06 API design](06-api-design.md) | [Event contract](../events.md), [Manual 4: event contract](../manual/04-event-contract.md), [Idempotency](../idempotency.md), [KYC API](../../microservices/KYC/docs/api.md), [Wallet API](../../microservices/Wallet/docs/api.md), [Wiki: events and messaging](../wiki/Events-and-Messaging.md), [Wiki: API gateway](../wiki/API-Gateway.md) |
| Security design | [07 Security design](07-security-design.md) | [Identity (Chabi)](../identity.md), [Manual 7: security and identity](../manual/07-security-identity.md) |
| Testing | [08 Test plan](08-test-plan.md) | [Manual 9: testing](../manual/09-testing.md), [KYC testing](../../microservices/KYC/docs/testing.md), [Wiki: testing strategy](../wiki/Testing-Strategy.md), [Storyline E2E](../../tests/Storyline.EndToEndTests/README.md) |
| Deployment and release | [09 Deployment and release](09-deployment-and-release.md), [C4 deployment diagram](04-c4/c4-deployment.svg) | [devops/README.md](../../devops/README.md), [Manual 5: getting started](../manual/05-getting-started.md), [Manual 10: CI/CD](../manual/10-ci-cd.md), [KYC configuration](../../microservices/KYC/docs/configuration.md), [Wiki: getting started](../wiki/Getting-Started.md) |
| Operations and maintenance | [10 Operations and maintenance](10-operations-and-maintenance.md) | [Manual 8: observability](../manual/08-observability.md), [Manual 11: operations](../manual/11-operations.md), [Manual 12: extending](../manual/12-extending.md), [How to add a service](../wiki/How-to-add-a-service.md), [KYC review findings](../../microservices/KYC/docs/review-findings.md), [Development to-do](../development-todo.md) |

## Existing documentation

### Manual

The [Developer and Operator Manual](../manual/README.md) (13 chapters, also as a PDF) is the end-to-end narrative:

1. [Overview and the wallet story](../manual/01-overview.md)
2. [Architecture](../manual/02-architecture.md)
3. [The services one by one](../manual/03-services.md)
4. [The event contract](../manual/04-event-contract.md)
5. [Getting started](../manual/05-getting-started.md)
6. [Clients](../manual/06-clients.md)
7. [Security and identity](../manual/07-security-identity.md)
8. [Observability](../manual/08-observability.md)
9. [Testing](../manual/09-testing.md)
10. [CI/CD](../manual/10-ci-cd.md)
11. [Operations and troubleshooting](../manual/11-operations.md)
12. [Extending the system](../manual/12-extending.md)
13. [Appendices: glossary, configuration reference, port map, source documents](../manual/13-appendices.md)

### Cross-service references

| Document | Covers |
|---|---|
| [docs/wallet/README.md](../wallet/README.md) | The storyline, the six core cases, sagas, topics, wallet model, decisions; Archify diagrams in [docs/wallet/diagrams](../wallet/diagrams) |
| [docs/system-design/README.md](../system-design/README.md) | Whole-system diagrams: system landscape, architecture, event backbone, transfer and withdrawal sagas, idempotency layers, KYC onboarding, Clean Architecture |
| [docs/events.md](../events.md) | The event contract: topics, keys, headers, payloads, personal data rules, dead letters, versioning |
| [docs/idempotency.md](../idempotency.md) | The three idempotency rules (requests, messages, partner calls) and where each service applies them |
| [docs/identity.md](../identity.md) | Chabi, token flow, roles and permissions, the `identity` overlay |
| [docs/wiki](../wiki/Home.md) | Wiki pages per service and topic, FAQ, roadmap, [How to add a service](../wiki/How-to-add-a-service.md) |

### Service documentation

| Service | README | Further documents |
|---|---|---|
| KYC | [README](../../microservices/KYC/README.md) | [architecture](../../microservices/KYC/docs/architecture.md), [API](../../microservices/KYC/docs/api.md), [configuration](../../microservices/KYC/docs/configuration.md), [testing](../../microservices/KYC/docs/testing.md), [observability](../../microservices/KYC/docs/observability.md), [review findings](../../microservices/KYC/docs/review-findings.md) |
| Wallet | [README](../../microservices/Wallet/README.md) | [API](../../microservices/Wallet/docs/api.md) |
| Screening | [README](../../microservices/Screening/README.md) | |
| Payout | [README](../../microservices/Payout/README.md) | |
| Notification | [README](../../microservices/Notification/README.md) | |
| Accounting | [README](../../microservices/Accounting/README.md) | |
| Gateway | [README](../../microservices/Gateway/README.md) | |
| Audit (Go) | [README](../../microservices/Audit/README.md) | |
| Analytics (Go) | [README](../../microservices/Analytics/README.md) | |
| Realtime (Go) | [README](../../microservices/Realtime/README.md) | |

### Architecture decision records

The ADRs live with KYC, the reference service; their decisions (outbox, inbox-driven projections, eventual consistency)
were adopted by every .NET service.

| ADR | Decision | Status |
|---|---|---|
| [0001](../../microservices/KYC/docs/adr/0001-net10-and-central-package-management.md) | Target .NET 10 and manage packages centrally | Accepted |
| [0002](../../microservices/KYC/docs/adr/0002-validation-pipeline-and-problem-details.md) | Validate in the mediator pipeline; report errors as problem details | Accepted |
| [0003](../../microservices/KYC/docs/adr/0003-integration-event-publishing.md) | Publish integration events after commit; tolerate broker outage | Superseded by the transactional outbox |
| [0004](../../microservices/KYC/docs/adr/0004-read-model-consistency.md) | CQRS with an eventually consistent read model | Accepted; projections moved to KYC.Worker (0005) |
| [0005](../../microservices/KYC/docs/adr/0005-projections-from-the-outbox.md) | Drive the read models from the outbox through a worker with an inbox | Accepted |
| [0006](../../microservices/KYC/docs/adr/0006-event-sourced-customer.md) | The customer is event sourced: its EventStoreDB stream is the source of truth | Accepted |

## Identifiers used across the set

- Use cases: `UC-01` to `UC-06` (the six core cases), `UC-07` onward for supporting operator cases
  ([01-requirements.md](01-requirements.md#3-use-cases)).
- Functional requirements: `FR-<AREA>-<nn>`, for example `FR-KYC-01`, `FR-WAL-03`.
- Non-functional requirements: `NFR-<CATEGORY>-<nn>`, for example `NFR-PERF-01`, `NFR-PRIV-02`.

The [test plan](08-test-plan.md) maps these ids to the tests that verify them.
