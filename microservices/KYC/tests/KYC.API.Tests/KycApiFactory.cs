using System.Collections.Concurrent;
using KYC.Application.Abstractions;
using KYC.Application.Abstractions.Jobs;
using KYC.Application.UseCases.Analytics.Repositories;
using KYC.Application.UseCases.Customers.DTOs;
using KYC.Application.UseCases.Customers.Repositories;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.Aggregates.CustomerAggregate.Events;
using KYC.Domain.SeedWork;
using KYC.Read.Mongo.Infrastructure.EventHandlers;
using KYC.Search.Elasticsearch.Infrastructure.Index;
using Mehedi.Application.SharedKernel.Services;
using KYC.Application.UseCases.Customers.IntegrationEvents;
using Mehedi.Mediator;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using NSubstitute;

namespace KYC.API.Tests;

/// <summary>
/// Hosts the real API pipeline (routing, model binding, mediator, validation, exception handling, JSON)
/// in memory. Only the infrastructure edges are replaced:
/// the write repository and unit of work keep the customers in a dictionary, and saving projects them into a second
/// dictionary that plays the read model (what the Mongo projection does in production);
/// the cache never caches, integration events are collected in <see cref="Outbox"/> instead of an outbox table,
/// and background jobs run inline through <see cref="InMemoryJobs"/> instead of the PostgreSQL job store.
/// </summary>
public sealed class KycApiFactory : WebApplicationFactory<Program>
{
    /// <summary>Stands in for SQL Server (write).</summary>
    public ConcurrentDictionary<Guid, Customer> Aggregates { get; } = new();

    /// <summary>Stands in for MongoDB (read).</summary>
    public ConcurrentDictionary<Guid, CustomerQueryModel> Customers { get; } = new();

    /// <summary>Stands in for the outbox table: what saving staged for publication, in order.</summary>
    public ConcurrentQueue<IntegrationEvent> Outbox { get; } = new();

    /// <summary>Stands in for Elasticsearch: searches <see cref="Customers"/>.</summary>
    public InMemoryCustomerSearch Search { get; }

    public KycApiFactory() => Search = new InMemoryCustomerSearch(Customers);
    /// <summary>Stands in for ClickHouse (analytics); <c>Analytics:Enabled</c> is false in Testing.</summary>
    public FakeKycAnalytics Analytics { get; } = new();

    private static readonly CustomerIntegrationEventMapper Mapper = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Loads appsettings.Testing.json (placeholder connection strings, BackgroundJobs:Enabled=false).
        builder.UseEnvironment("Testing");

        builder.ConfigureTestServices(services =>
        {
            var repository = Substitute.For<ICustomerRepository>();
            repository.AddAsync(Arg.Any<Customer>(), Arg.Any<CancellationToken>()).Returns(call =>
            {
                var customer = call.Arg<Customer>();
                Aggregates[customer.Id] = customer;
                return Task.CompletedTask;
            });
            repository.GetByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(call =>
                Task.FromResult(Aggregates.GetValueOrDefault(call.Arg<Guid>()) is { IsDeleted: false } customer ? customer : null));

            var queryRepository = Substitute.For<ICustomerQueryRepository>();
            queryRepository.GetByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(call =>
                Task.FromResult(Customers.GetValueOrDefault(call.Arg<Guid>())!));
            queryRepository.GetAllAsync().Returns(_ =>
                Task.FromResult<IEnumerable<CustomerQueryModel>>(Customers.Values.ToList()));

            // Saving "projects" what the aggregates raised, with the real projection code's mapping.
            var unitOfWork = Substitute.For<IUnitOfWork>();
            unitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>()).Returns(_ =>
            {
                foreach (var customer in Aggregates.Values)
                {
                    foreach (var domainEvent in customer.DomainEvents)
                    {
                        // Like the real unit of work: stage the integration event, then project.
                        if (Mapper.Map(domainEvent) is { } integrationEvent)
                        {
                            Outbox.Enqueue(integrationEvent);
                        }

                        Project(domainEvent);
                    }

                    customer.ClearDomainEvents();
                }

                return Task.FromResult(true);
            });

            services.RemoveAll<ICustomerRepository>();
            services.RemoveAll<ICustomerQueryRepository>();
            services.RemoveAll<IUnitOfWork>();
            services.RemoveAll<ICacheService>();
            services.RemoveAll<IKycAnalytics>();

            services.AddSingleton(repository);
            services.AddSingleton(queryRepository);
            services.AddSingleton(unitOfWork);
            services.AddSingleton<ICacheService, PassThroughCacheService>();

            services.RemoveAll<IJobScheduler>();
            services.RemoveAll<IJobStatusReader>();
            services.AddSingleton<InMemoryJobs>();
            services.AddSingleton<IJobScheduler>(provider => provider.GetRequiredService<InMemoryJobs>());
            services.AddSingleton<IJobStatusReader>(provider => provider.GetRequiredService<InMemoryJobs>());
            // Search: no Elasticsearch, and no startup index creation trying to reach one.
            services.RemoveAll<ICustomerSearch>();
            services.AddSingleton<ICustomerSearch>(Search);
            foreach (var initializer in services
                         .Where(descriptor => descriptor.ServiceType == typeof(IHostedService) &&
                                              descriptor.ImplementationType == typeof(SearchIndexInitializer))
                         .ToList())
            {
                services.Remove(initializer);
            }
            services.AddSingleton<IKycAnalytics>(Analytics);
        });
    }

    private void Project(IDomainEvent domainEvent)
    {
        switch (domainEvent)
        {
            case CustomerCreatedDomainEvent created:
                Customers[created.Id] = CustomerEventHandler.ToQueryModel(created);
                break;
            case CustomerUpdatedDomainEvent updated:
                Customers[updated.Id] = CustomerEventHandler.ToQueryModel(updated);
                break;
            case CustomerVerifiedDomainEvent verified:
                Customers[verified.Id] = Customers[verified.Id].WithStatus("Verified");
                break;
            case CustomerRejectedDomainEvent rejected:
                Customers[rejected.Id] = Customers[rejected.Id].WithStatus("Rejected", rejected.Reason);
                break;
            case CustomerDeletedDomainEvent deleted:
                Customers.TryRemove(deleted.Id, out _);
                break;
        }
    }
}
