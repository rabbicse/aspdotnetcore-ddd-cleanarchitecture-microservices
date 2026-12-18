using KYC.Application.Abstractions;
using KYC.Application.UseCases.Customers.IntegrationEvents;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.SeedWork;
using KYC.Domain.ValueObjects;
using KYC.Write.Infrastructure;
using KYC.Write.Infrastructure.EventSourcing;
using KYC.Write.Infrastructure.EventSourcing.Publishing;
using KYC.Write.Infrastructure.Persistence;
using Mehedi.EventBus;
using Mehedi.Mediator;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using NSubstitute;

namespace KYC.Infrastructure.UnitTests.Write;

/// <summary>
/// The real event-sourced write side (repository, unit of work, reservations, idempotency store, publisher) on an
/// in-memory event store and SQLite for the relational part (idempotency index, outbox, checkpoint). Each scope is one
/// request, with its own context and connection.
/// </summary>
public sealed class EventSourcedWriteSide : IAsyncDisposable
{
    public static readonly DateTime Start = new(2026, 12, 18, 9, 0, 0, DateTimeKind.Utc);

    private readonly SqliteConnection _keepAlive;

    private EventSourcedWriteSide(SqliteConnection keepAlive, ServiceProvider services, InMemoryEventStreamStore store, MovableClock clock)
    {
        _keepAlive = keepAlive;
        Services = services;
        Store = store;
        Clock = clock;
    }

    public ServiceProvider Services { get; }

    public InMemoryEventStreamStore Store { get; }

    public MovableClock Clock { get; }

    public static async Task<EventSourcedWriteSide> CreateAsync(Action<IServiceCollection>? configure = null)
    {
        // A named shared in-memory database: separate connections (one per scope) see one database.
        var keepAlive = new SqliteConnection($"Data Source=kyc-es-{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
        await keepAlive.OpenAsync();

        var clock = new MovableClock(Start);
        var store = new InMemoryEventStreamStore(clock);
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<TimeProvider>(clock);
        services.AddEventBus(bus => bus.AddEventsFromAssembly(typeof(KycTopics).Assembly));
        services.AddWriteStore(options => options.UseSqlite(keepAlive.ConnectionString));
        services.AddSingleton<IEventStreamStore>(store);
        services.AddSingleton(Substitute.For<IPublisher>());
        services.AddSingleton<IIntegrationEventMapper, CustomerIntegrationEventMapper>();
        services.AddSingleton<CustomerEventPublisher>();
        services.RemoveAll<IHostedService>();
        configure?.Invoke(services);
        var provider = services.BuildServiceProvider();

        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.EnsureCreatedAsync();
        return new EventSourcedWriteSide(keepAlive, provider, store, clock);
    }

    public static Customer NewCustomer(string? owner = null, Guid? id = null, string first = "Ada") => Customer.Register(
        PersonName.Create(first, "Lovelace"), DateOfBirth.Create(new DateOnly(1990, 5, 17), TimeProvider.System),
        new Address("1 Main St", "London", null, "UK", "N1"), TimeProvider.System, owner, id);

    /// <summary>Adds and saves <paramref name="customer"/> in a scope of its own.</summary>
    public async Task SaveNewAsync(Customer customer)
    {
        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ICustomerRepository>().AddAsync(customer);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    /// <summary>Loads the customer in a new scope, changes it and saves.</summary>
    public async Task ChangeAsync(Guid id, Action<Customer> change)
    {
        await using var scope = Services.CreateAsyncScope();
        var customer = await scope.ServiceProvider.GetRequiredService<ICustomerRepository>().GetByIdIncludingDeletedAsync(id)
                       ?? throw new InvalidOperationException("No such customer.");
        change(customer);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    public async Task<Customer?> LoadAsync(Guid id)
    {
        await using var scope = Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<CustomerStreamReader>().LoadAsync(id, CancellationToken.None);
    }

    public async ValueTask DisposeAsync()
    {
        await Services.DisposeAsync();
        await _keepAlive.DisposeAsync();
    }
}

/// <summary>A clock the test moves.</summary>
public sealed class MovableClock(DateTime start) : TimeProvider
{
    private DateTimeOffset _now = new(start, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}
