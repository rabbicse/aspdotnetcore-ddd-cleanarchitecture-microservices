using System.Collections.Concurrent;
using KYC.Application.Abstractions.Documents;
using KYC.Application.Abstractions.Jobs;
using KYC.Application.UseCases.Analytics.Repositories;
using KYC.Application.UseCases.Customers.DTOs;
using KYC.Application.UseCases.Customers.Repositories;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Application.UseCases.Customers.Projections;
using KYC.Write.Infrastructure.EventSourcing;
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
/// Hosts the real API pipeline (routing, model binding, mediator, validation, exception handling, JSON) and the real
/// event-sourced write side (repository, unit of work, owner reservations, idempotency store) in memory. Only the
/// infrastructure edges are replaced: the event store is an <see cref="InMemoryEventStreamStore"/> and the
/// <c>idempotency_keys</c> index a dictionary; every append is mapped to its integration events (<see cref="Outbox"/>,
/// what KYC.API's publisher stages from the subscription in production) and projected into a dictionary that plays the
/// read model (what KYC.Worker's Mongo projection does, a moment later). The cache never caches, and background jobs
/// run inline through <see cref="InMemoryJobs"/> instead of the PostgreSQL job store.
/// </summary>
public class KycApiFactory : WebApplicationFactory<Program>
{
    /// <summary>Stands in for EventStoreDB: the customers' streams (and the owner reservations).</summary>
    public InMemoryEventStreamStore Store { get; }

    /// <summary>Every customer, rebuilt from its stream (the write model).</summary>
    public IReadOnlyDictionary<Guid, Customer> Aggregates => Store.StreamNames
        .Where(stream => stream.StartsWith(CustomerStreams.CustomerPrefix, StringComparison.Ordinal))
        .Select(stream => Rehydrate(Store.All.Where(stored => stored.Stream == stream)))
        .ToDictionary(customer => customer.Id);

    /// <summary>Stands in for MongoDB (read).</summary>
    public ConcurrentDictionary<Guid, CustomerQueryModel> Customers { get; } = new();

    /// <summary>Stands in for the outbox table: what the publisher stages from the appended events, in order.</summary>
    public ConcurrentQueue<IntegrationEvent> Outbox { get; } = new();

    /// <summary>Stands in for Elasticsearch: searches <see cref="Customers"/>.</summary>
    public InMemoryCustomerSearch Search { get; }

    /// <summary>Stands in for ClickHouse (analytics); <c>Analytics:Enabled</c> is false in Testing.</summary>
    public FakeKycAnalytics Analytics { get; } = new();

    /// <summary>Stands in for S3 / MinIO (customer documents).</summary>
    public FakeDocumentStorage Documents { get; } = new();

    /// <summary>Stands in for the <c>idempotency_keys</c> table (the index over the records stored with the events).</summary>
    public InMemoryIdempotencyIndex Idempotency { get; } = new();

    private static readonly CustomerIntegrationEventMapper Mapper = new();
    private static readonly CustomerEventSerializer Serializer = new();

    private readonly RacingEventStreamStore _racing;
    private int _concurrentRegistrations;

    public KycApiFactory()
    {
        Search = new InMemoryCustomerSearch(Customers);
        Store = new InMemoryEventStreamStore();
        Store.Appended += OnAppended;
        _racing = new RacingEventStreamStore(Store);
    }

    /// <summary>
    /// Makes the next "does this owner have a customer?" check see nothing while another registration of the same owner
    /// commits right after it: the request in hand then loses the race at its save, on the owner's reservation stream,
    /// as when one user's two registrations (different keys, or sync and <c>/async</c>) arrive together.
    /// </summary>
    public void SimulateConcurrentRegistrationOnNextOwnerCheck() => Interlocked.Exchange(ref _concurrentRegistrations, 1);

    /// <summary>
    /// Makes another request with the same idempotency key store the same registration just before the next new
    /// customer stream is created: the request in hand then finds the stream there at its append, as when two requests
    /// with one key arrive together.
    /// </summary>
    public void SimulateConcurrentRequestOnNextAppend() => _racing.Arm();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Loads appsettings.Testing.json (placeholder connection strings, BackgroundJobs:Enabled=false,
        // EventSourcing:Publisher:Enabled=false).
        builder.UseEnvironment("Testing");

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IEventStreamStore>();
            services.AddSingleton<IEventStreamStore>(_racing);
            services.RemoveAll<IIdempotencyIndex>();
            services.AddSingleton<IIdempotencyIndex>(Idempotency);

            // The real repository, behind a seam that can let another registration of the owner win the race.
            services.RemoveAll<ICustomerRepository>();
            services.AddScoped<EventSourcedCustomerRepository>();
            services.AddScoped<ICustomerRepository>(provider => new RacingCustomerRepository(
                provider.GetRequiredService<EventSourcedCustomerRepository>(),
                provider.GetRequiredService<IServiceScopeFactory>(),
                () => Interlocked.Exchange(ref _concurrentRegistrations, 0) == 1));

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

            services.RemoveAll<ICustomerQueryRepository>();
            services.RemoveAll<ICacheService>();
            services.RemoveAll<IKycAnalytics>();
            services.AddSingleton(queryRepository);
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

    private static Customer Rehydrate(IEnumerable<StoredEvent> stream) =>
        Customer.Rehydrate(stream.Select(stored => Serializer.Deserialize(stored)!).ToList());

    /// <summary>
    /// Like the publisher and the worker together: stage the integration events of what was appended, then project
    /// the customer's current state with the real projection's mapping. Runs inside the store's append.
    /// </summary>
    private void OnAppended(IReadOnlyList<StoredEvent> appended)
    {
        var stream = appended[0].Stream;
        if (!stream.StartsWith(CustomerStreams.CustomerPrefix, StringComparison.Ordinal))
        {
            return;
        }

        foreach (var stored in appended)
        {
            if (Serializer.Deserialize(stored) is { } domainEvent && Mapper.Map(domainEvent) is { } outgoing)
            {
                Outbox.Enqueue(outgoing.Event);
            }
        }

        Project(Rehydrate(Store.All.Where(stored => stored.Stream == stream)));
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
