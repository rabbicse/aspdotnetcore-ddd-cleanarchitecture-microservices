# Mehedi Packages

The reusable building blocks behind these services are published as open-source NuGet packages, so you can use them
in your own Clean Architecture projects. These are the ones this repository depends on.

## Mehedi.Core.SharedKernel
[![NuGet](https://img.shields.io/nuget/v/Mehedi.Core.SharedKernel?color=512BD4)](https://www.nuget.org/packages/Mehedi.Core.SharedKernel)
DDD building blocks and query-side repository ports. · [Source](https://github.com/rabbicse/mehedi.core.sharedkernel)

## Mehedi.Application.SharedKernel
[![NuGet](https://img.shields.io/nuget/v/Mehedi.Application.SharedKernel?color=512BD4)](https://www.nuget.org/packages/Mehedi.Application.SharedKernel)
Application-layer primitives such as `Result<T>`. · [Source](https://github.com/rabbicse/mehedi.application.sharedkernel)

## Mehedi.EventBus.Abstractions and Mehedi.EventBus.Kafka
[![NuGet](https://img.shields.io/nuget/v/Mehedi.EventBus.Abstractions?color=512BD4)](https://www.nuget.org/packages/Mehedi.EventBus.Abstractions)
[![NuGet](https://img.shields.io/nuget/v/Mehedi.EventBus.Kafka?color=512BD4)](https://www.nuget.org/packages/Mehedi.EventBus.Kafka)
A broker-agnostic event bus and its Apache Kafka implementation. ·
[Abstractions](https://github.com/rabbicse/mehedi.eventbus.abstractions) · [Kafka](https://github.com/rabbicse/mehedi.eventbus.kafka)

## Mehedi.Hangfire.Extensions
[![NuGet](https://img.shields.io/nuget/v/Mehedi.Hangfire.Extensions?color=512BD4)](https://www.nuget.org/packages/Mehedi.Hangfire.Extensions)
Run commands as Hangfire background jobs. · [Source](https://github.com/rabbicse/mehedi.hangfire.extensions)

## Mehedi.Write.RDBMS.Infrastructure.Abstractions
[![NuGet](https://img.shields.io/nuget/v/Mehedi.Write.RDBMS.Infrastructure.Abstractions?color=512BD4)](https://www.nuget.org/packages/Mehedi.Write.RDBMS.Infrastructure.Abstractions)
Write-side EF Core base classes, used by the Ordering service. · [Source](https://github.com/rabbicse/mehedi.write.rdbms.infrastructure.abstructions)

## Coming next: Mehedi.Mediator
[![NuGet](https://img.shields.io/nuget/v/Mehedi.Mediator?color=512BD4)](https://www.nuget.org/packages/Mehedi.Mediator)
A small, fast in-process mediator for .NET: requests, notifications, streams and ordered pipeline behaviors. It will
replace MediatR across the services. · [Source](https://github.com/rabbicse/mehedi.mediator)
