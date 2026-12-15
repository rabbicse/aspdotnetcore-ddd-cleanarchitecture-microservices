# Domain Driven Design(DDD) and Clean Architecture with ASP.NET Core and C#
Develop microservices in ASP.NET Core and C# with the following patterns and principles
- Domain Driven Design (DDD)
- Clean Architecture
- Command Query Responsibility Segregation (CQRS)
- Event Sourcing
- Event Driven Architecture
- REST Api

## Getting started
The KYC microservice lives in [`microservices/KYC`](microservices/KYC). Its README explains how to run it with one command (`devops/scripts/up.sh`; the Compose files and all local/CI infrastructure live in [`devops`](devops)), and the [docs](microservices/KYC/docs) cover architecture, API, configuration, testing (unit, integration, end-to-end, load) and the code review.

## Technologies
- C#
- ASP.NET Core 10 (.NET 10)
- MediatR
- Hangfire
- EntityFrameworkCore
- Apache Kafka
- EventStoreDB
- Redis
- MongoDB
- Postgres
- Microsoft SQL Server
- Docker and Docker Compose

## References
- [CQRS](https://martinfowler.com/bliki/CQRS.html)
- [eShop](https://github.com/dotnet/eShop)
- [CodeOpinion](https://www.youtube.com/@CodeOpinion)
- [MilanJovanovicTech](https://www.youtube.com/@MilanJovanovicTech)
- [Clean Architecture Solution Template](https://github.com/jasontaylordev/CleanArchitecture)
- [ASP.NET Core C# CQRS Event Sourcing, REST API, DDD, SOLID Principles and Clean Architecture](https://github.com/jeangatto/ASP.NET-Core-Clean-Architecture-CQRS-Event-Sourcing)
