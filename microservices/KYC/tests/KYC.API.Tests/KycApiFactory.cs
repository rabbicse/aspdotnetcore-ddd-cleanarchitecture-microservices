using System.Collections.Concurrent;
using KYC.Application.Abstractions.Documents;
using KYC.Application.Abstractions.Idempotency;
using KYC.Application.Abstractions.Jobs;
using KYC.Application.UseCases.Analytics.Repositories;
using KYC.Application.UseCases.Customers.DTOs;
using KYC.Application.UseCases.Customers.Repositories;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Application.UseCases.Customers.Projections;
using KYC.Domain.SeedWork;
using KYC.Domain.Aggregates.CustomerAggregate.Events;
using KYC.Domain.ValueObjects;
using KYC.Read.Mongo.Infrastructure.Projections;
using KYC.Search.Elasticsearch.Infrastructure.Index;
using Mehedi.Application.SharedKernel.Services;
using KYC.Application.UseCases.Customers.IntegrationEvents;
using Mehedi.EventBus;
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
/// dictionary that plays the read model (what KYC.Worker's Mongo projection does in production, a moment later);
/// the cache never caches, integration events are collected in <see cref="Outbox"/> instead of an outbox table,
/// and background jobs run inline through <see cref="InMemoryJobs"/> instead of the PostgreSQL job store.
/// </summary>
public class KycApiFactory : WebApplicationFactory<Program>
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

    /// <summary>Stands in for S3 / MinIO (customer documents).</summary>
    public FakeDocumentStorage Documents { get; } = new();

    /// <summary>Stands in for the <c>idempotency_keys</c> table; committed by the fake unit of work.</summary>
    public InMemoryIdempotencyStore Idempotency { get; } = new();

    private static readonly CustomerIntegrationEventMapper Mapper = new();

    private int _concurrentRegistrations;

    /// <summary>
    /// Makes the next "does this owner have a customer?" check see nothing while another registration of the same owner
    /// commits right after it: the request in hand then loses the race at its save, on the store's unique owner index,
    /// as when one user's two registrations (different keys, or sync and <c>/async</c>) arrive together.
    /// </summary>
    public void SimulateConcurrentRegistrationOnNextOwnerCheck() => Interlocked.Exchange(ref _concurrentRegistrations, 1);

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
            repository.GetByIdIncludingDeletedAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(call =>
                Task.FromResult(Aggregates.GetValueOrDefault(call.Arg<Guid>())));
            repository.ExistsForOwnerAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
            {
                var owner = call.Arg<string>();
                if (Interlocked.Exchange(ref _concurrentRegistrations, 0) == 1)
                {
                    // Another registration of this owner commits right after this check saw nothing.
                    var other = Customer.Register(PersonName.Create("Other", "Request"),
                        DateOfBirth.Create(new DateOnly(1990, 1, 1), TimeProvider.System), null, TimeProvider.System, owner);
                    other.ClearDomainEvents();
                    Aggregates[other.Id] = other;
                    return Task.FromResult(false);
                }

                return Task.FromResult(Aggregates.Values.Any(customer => !customer.IsDeleted && customer.OwnerId == owner));
            });

            var queryRepository = Substitute.For<ICustomerQueryRepository>();
            queryRepository.GetByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(call =>
                Task.FromResult(Customers.GetValueOrDefault(call.Arg<Guid>())!));
            queryRepository.GetByOwnerAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
                Task.FromResult(Customers.Values.OrderBy(customer => customer.Id)
                    .FirstOrDefault(customer => customer.OwnerId == call.Arg<string>())));
            queryRepository.GetCollectionAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(call =>
            {
                // Like the Mongo repository: ordered by id, skip/take.
                var (page, pageSize) = (call.ArgAt<int>(0), call.ArgAt<int>(1));
                var all = Customers.Values.OrderBy(customer => customer.Id).ToList();
                return Task.FromResult(new Mehedi.Core.SharedKernel.PagedResult<CustomerQueryModel>(
                    all.Count, all.Skip((page - 1) * pageSize).Take(pageSize)));
            });

            // Saving "projects" what the aggregates raised, with the real projection code's mapping.
            var unitOfWork = Substitute.For<IUnitOfWork>();
            unitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>()).Returns(_ =>
            {
                // Like the write store's unique owner index: a new customer whose owner already has a live customer is
                // refused, and nothing of the save is kept.
                var refused = Aggregates.Values
                    .Where(customer => customer.DomainEvents.OfType<CustomerCreatedDomainEvent>().Any()
                                       && customer is { IsDeleted: false, OwnerId: not null }
                                       && Aggregates.Values.Any(other => other.Id != customer.Id && !other.IsDeleted
                                                                         && other.OwnerId == customer.OwnerId
                                                                         && !other.DomainEvents.OfType<CustomerCreatedDomainEvent>().Any()))
                    .ToList();
                if (refused.Count > 0)
                {
                    refused.ForEach(customer => Aggregates.TryRemove(customer.Id, out Customer? _));
                    Idempotency.Discard();
                    throw new OwnerAlreadyHasCustomerException();
                }

                // Like the real unit of work: the idempotency keys commit with the change, or nothing does.
                Idempotency.Commit();

                foreach (var customer in Aggregates.Values.Where(customer => customer.DomainEvents.Count > 0))
                {
                    // Like the real unit of work: stage the integration events.
                    foreach (var domainEvent in customer.DomainEvents)
                    {
                        if (Mapper.Map(domainEvent) is { } outgoing)
                        {
                            Outbox.Enqueue(outgoing.Event);
                        }
                    }

                    // Like the worker: project the customer's current state with the real projection's mapping.
                    Project(customer);
                    customer.ClearDomainEvents();
                }

                return Task.FromResult(true);
            });

            services.RemoveAll<ICustomerRepository>();
            services.RemoveAll<ICustomerQueryRepository>();
            services.RemoveAll<IUnitOfWork>();
            services.RemoveAll<IIdempotencyStore>();
            services.AddSingleton<IIdempotencyStore>(Idempotency);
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
            services.RemoveAll<IDocumentStorage>();
            services.AddSingleton<IDocumentStorage>(Documents);
        });
    }

    private void Project(Customer customer)
    {
        var snapshot = CustomerSnapshot.From(customer);
        if (snapshot.IsDeleted)
        {
            Customers.TryRemove(customer.Id, out _);
            return;
        }

        Customers[customer.Id] = MongoCustomerProjection.ToQueryModel(snapshot);
    }
}
