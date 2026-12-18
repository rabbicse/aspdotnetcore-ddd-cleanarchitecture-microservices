<p align="center"><img src="https://raw.githubusercontent.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/master/assets/banner.svg" alt="DDD · Clean Architecture · Microservices on .NET 10" width="100%"></p>

# Welcome

This wiki explains **why** the code in this repository looks the way it does. The repository's
[README](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices#readme) gets you running in
minutes, and each service's `docs/` folder is the precise reference. The wiki sits between the two: concept guides,
design walkthroughs and answers to the questions people ask most.

## Start here

| If you want to… | Read |
|---|---|
| Run the system on your machine | [[Getting Started]] |
| Understand the big picture | [[Architecture Overview]] |
| See how DDD is applied to a real workflow | [[Domain Model]] |
| Learn how reads and writes are separated | [[CQRS and Read Models]] |
| Follow an event from the aggregate to Kafka | [[Events and Messaging]] |
| Know how the code is tested | [[Testing Strategy]] |
| Reuse the building blocks in your own project | [[Mehedi Packages]] |
| Read about one service | the [service pages](#the-services) below |
| See what is done and what is next | [[Roadmap]] |
| Get a quick answer | [[FAQ]] |

## The services

One page per service, linking to its README and docs:

| Service | What it does | Built with |
|---|---|---|
| [[KYC Service]] | Customer registration and verification; the reference service | C#, PostgreSQL / SQL Server, EventStoreDB, MongoDB, Elasticsearch, ClickHouse, MinIO |
| [[Screening Service]] | AML screening of names and transfers, fuzzy matching fed by CDC | C#, PostgreSQL, Elasticsearch, Debezium |
| [[Wallet Service]] | Wallets, top-ups, transfer and withdrawal sagas, double-entry ledger | C#, PostgreSQL |
| [[Payout Service]] | Withdrawals to a fake, unreliable bank asked over Kafka: retries, answer deadline, partner idempotency | C#, PostgreSQL |
| [[Partners Service]] | The fake card gateway and bank, reached only through Kafka (worker only) | C#, PostgreSQL |
| [[Notification Service]] | Emails customers about onboarding and money (worker only) | C#, PostgreSQL, SMTP |
| [[Accounting Service]] | General ledger built from the events | C#, PostgreSQL |
| [[API Gateway]] | One entry point: routes, rate limits, edge auth | C#, YARP |
| [[Audit Service]] | Envelope-only audit trail of every event | Go, ClickHouse |
| [[Analytics Service]] | Cross-service business analytics | Go, ClickHouse |
| [[Realtime Service]] | WebSocket push of a user's own events | Go |

- **Identity**: [Chabi](https://github.com/rabbicse/chabi) is the identity provider (compose overlay `identity`); the
  APIs verify its JWTs. See [identity.md](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/docs/identity.md).
- **Clients and tools**: a Next.js web app (`clients/web`), a Flutter app (`clients/mobile`) and a Go message sandbox
  (`tools/message-sandbox`, fake SMTP and SMS). The [wallet design](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/docs/wallet/README.md)
  tells the story they walk through.
