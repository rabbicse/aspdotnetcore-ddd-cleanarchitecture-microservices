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

## Mehedi.* packages
The building blocks this showcase grew out of are published as separate open-source NuGet packages, each with its own repository.

| Package | What it is | Source |
|---|---|---|
| [![Mehedi.Mediator](https://img.shields.io/nuget/v/Mehedi.Mediator?label=Mehedi.Mediator)](https://www.nuget.org/packages/Mehedi.Mediator) | A small, fast in-process mediator for .NET 8/10: requests, notifications (sequential or parallel), streams and ordered pipeline behaviors on `Microsoft.Extensions.DependencyInjection`. The planned MediatR replacement for these services. | [mehedi.mediator](https://github.com/rabbicse/mehedi.mediator) |
| [![Mehedi.Core.SharedKernel](https://img.shields.io/nuget/v/Mehedi.Core.SharedKernel?label=Mehedi.Core.SharedKernel)](https://www.nuget.org/packages/Mehedi.Core.SharedKernel) | DDD base classes for the domain layer (entities, aggregates, value objects, domain events, query-side repository ports). | [mehedi.core.sharedkernel](https://github.com/rabbicse/mehedi.core.sharedkernel) |
| [![Mehedi.Core.SharedKernel.Net10](https://img.shields.io/nuget/v/Mehedi.Core.SharedKernel.Net10?label=Mehedi.Core.SharedKernel.Net10)](https://www.nuget.org/packages/Mehedi.Core.SharedKernel.Net10) | The same kernel with .NET 10-specific APIs. | [mehedi.core.sharedkernel](https://github.com/rabbicse/mehedi.core.sharedkernel) |
| [![Mehedi.Application.SharedKernel](https://img.shields.io/nuget/v/Mehedi.Application.SharedKernel?label=Mehedi.Application.SharedKernel)](https://www.nuget.org/packages/Mehedi.Application.SharedKernel) | Application-layer building blocks (`Result<T>`, pipeline behaviors, use-case abstractions). | [mehedi.application.sharedkernel](https://github.com/rabbicse/mehedi.application.sharedkernel) |
| [![Mehedi.Write.RDBMS.Infrastructure.Abstractions](https://img.shields.io/nuget/v/Mehedi.Write.RDBMS.Infrastructure.Abstractions?label=Mehedi.Write.RDBMS.Infrastructure.Abstractions)](https://www.nuget.org/packages/Mehedi.Write.RDBMS.Infrastructure.Abstractions) | Write-side relational infrastructure base classes (EF Core unit of work and repositories). | [mehedi.write.rdbms.infrastructure.abstructions](https://github.com/rabbicse/mehedi.write.rdbms.infrastructure.abstructions) |
| [![Mehedi.Read.NoSql.Infrastructure.Abstractions](https://img.shields.io/nuget/v/Mehedi.Read.NoSql.Infrastructure.Abstractions?label=Mehedi.Read.NoSql.Infrastructure.Abstractions)](https://www.nuget.org/packages/Mehedi.Read.NoSql.Infrastructure.Abstractions) | Read-side NoSQL infrastructure base classes for CQRS projections. | [mehedi.read.nosql.infrastructure.abstractions](https://github.com/rabbicse/mehedi.read.nosql.infrastructure.abstractions) |
| [![Mehedi.EventBus.Abstractions](https://img.shields.io/nuget/v/Mehedi.EventBus.Abstractions?label=Mehedi.EventBus.Abstractions)](https://www.nuget.org/packages/Mehedi.EventBus.Abstractions) | Broker-agnostic event bus contracts for Kafka, RabbitMQ and others. | [mehedi.eventbus.abstractions](https://github.com/rabbicse/mehedi.eventbus.abstractions) |
| [![Mehedi.EventBus.Kafka](https://img.shields.io/nuget/v/Mehedi.EventBus.Kafka?label=Mehedi.EventBus.Kafka)](https://www.nuget.org/packages/Mehedi.EventBus.Kafka) | Apache Kafka implementation of the event bus. | [mehedi.eventbus.kafka](https://github.com/rabbicse/mehedi.eventbus.kafka) |
| [![Mehedi.Hangfire.Extensions](https://img.shields.io/nuget/v/Mehedi.Hangfire.Extensions?label=Mehedi.Hangfire.Extensions)](https://www.nuget.org/packages/Mehedi.Hangfire.Extensions) | Extension methods for running mediator requests as Hangfire background jobs. | [mehedi.hangfire.extensions](https://github.com/rabbicse/mehedi.hangfire.extensions) |
| [![Mehedi.Patterns.Observer](https://img.shields.io/nuget/v/Mehedi.Patterns.Observer?label=Mehedi.Patterns.Observer)](https://www.nuget.org/packages/Mehedi.Patterns.Observer) | Observer pattern implementation, part of a set of reusable patterns for .NET, WPF and WinForms. | [mehedi-design-patterns](https://github.com/rabbicse/mehedi-design-patterns) |
| [![Mehedi.CleanArchitecture.Template](https://img.shields.io/nuget/v/Mehedi.CleanArchitecture.Template?label=Mehedi.CleanArchitecture.Template)](https://www.nuget.org/packages/Mehedi.CleanArchitecture.Template) | A `dotnet new` Clean Architecture solution template with DDD, CQRS, event-driven architecture, EF Core and Docker. | [mehedi-cleanarch-template](https://github.com/rabbicse/mehedi-cleanarch-template) |

Related: [Chabi](https://github.com/rabbicse/chabi), a lightweight identity and authentication server in Go, is the planned identity provider for these services.

## References
- [CQRS](https://martinfowler.com/bliki/CQRS.html)
- [eShop](https://github.com/dotnet/eShop)
- [CodeOpinion](https://www.youtube.com/@CodeOpinion)
- [MilanJovanovicTech](https://www.youtube.com/@MilanJovanovicTech)
- [Clean Architecture Solution Template](https://github.com/jasontaylordev/CleanArchitecture)
- [ASP.NET Core C# CQRS Event Sourcing, REST API, DDD, SOLID Principles and Clean Architecture](https://github.com/jeangatto/ASP.NET-Core-Clean-Architecture-CQRS-Event-Sourcing)
