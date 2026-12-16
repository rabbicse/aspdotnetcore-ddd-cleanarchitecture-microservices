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
| See what is coming next | [[Roadmap]] |
| Get a quick answer | [[FAQ]] |

## The services

- **KYC** (complete): customer registration and verification, the reference implementation of every pattern here.
- **Screening, Wallet, Payout, Notification** (planned): a small digital wallet around KYC: AML screening, top-up,
  P2P transfers and withdrawals as sagas, and customer notifications. See the
  [wallet storyline](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/docs/wallet/README.md).
- **Identity**: [Chabi](https://github.com/rabbicse/chabi) is the identity provider (compose overlay `identity`); the APIs verify its JWTs. See [identity.md](https://github.com/rabbicse/aspdotnetcore-ddd-cleanarchitecture-microservices/blob/master/docs/identity.md).
