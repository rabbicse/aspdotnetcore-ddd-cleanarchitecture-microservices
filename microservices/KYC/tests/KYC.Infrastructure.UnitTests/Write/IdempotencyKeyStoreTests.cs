using KYC.Application.Abstractions;
using KYC.Application.Abstractions.Idempotency;
using KYC.Application.UseCases.Customers.IntegrationEvents;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.SeedWork;
using KYC.Domain.ValueObjects;
using KYC.Write.Infrastructure;
using KYC.Write.Infrastructure.Persistence;
using Mehedi.EventBus;
using Mehedi.Mediator;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace KYC.Infrastructure.UnitTests.Write;

/// <summary>
/// The real write side (unit of work, <c>idempotency_keys</c>, outbox) on SQLite: a key is saved with the change in one
/// transaction, a key another request stored first rolls the change back as <see cref="IdempotencyKeyInUseException"/>,
/// and the cleanup deletes keys past their lifetime.
/// </summary>
public sealed class IdempotencyKeyStoreTests : IAsyncLifetime
{
    private static readonly DateTime Now = new(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc);

    // A named shared in-memory database: separate connections (one per scope, like separate requests) see one database.
    private readonly SqliteConnection _keepAlive = new($"Data Source=kyc-idempotency-{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
    private ServiceProvider _services = null!;

    public async Task InitializeAsync()
    {
        await _keepAlive.OpenAsync();
        var services = new ServiceCollection().AddLogging();
        services.AddEventBus(bus => bus.AddEventsFromAssembly(typeof(KycTopics).Assembly));
        services.AddWriteStore(options => options.UseSqlite(_keepAlive.ConnectionString));
        services.AddSingleton(Substitute.For<IPublisher>());
        services.AddSingleton<IIntegrationEventMapper, CustomerIntegrationEventMapper>();
        _services = services.BuildServiceProvider();

        await using var scope = _services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        await _services.DisposeAsync();
        await _keepAlive.DisposeAsync();
    }

    private static Customer NewCustomer() => Customer.Register(
        PersonName.Create("Ada", "Lovelace"), DateOfBirth.Create(new DateOnly(1990, 5, 17), TimeProvider.System), null, TimeProvider.System);

    private static IdempotencyRecord Record(string key, DateTime? createdOn = null) =>
        new(key, "customers.create", new string('a', 64), 201, """{"id":"x"}""", createdOn ?? Now);

    /// <summary>One request: stages a customer and the key in its own scope (its own context and connection).</summary>
    private static async Task<(IUnitOfWork UnitOfWork, Customer Customer)> StageAsync(AsyncServiceScope scope, string key)
    {
        var customer = NewCustomer();
        await scope.ServiceProvider.GetRequiredService<ICustomerRepository>().AddAsync(customer);
        scope.ServiceProvider.GetRequiredService<IIdempotencyStore>().Add(Record(key));
        return (scope.ServiceProvider.GetRequiredService<IUnitOfWork>(), customer);
    }

    private async Task<bool> CustomerExistsAsync(Guid id)
    {
        await using var scope = _services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Customers.AnyAsync(c => c.Id == id);
    }

    [Fact]
    public async Task A_key_is_saved_with_the_change_and_found_afterwards()
    {
        await using (var scope = _services.CreateAsyncScope())
        {
            var (unitOfWork, _) = await StageAsync(scope, "k1");
            Assert.True(await unitOfWork.SaveChangesAsync());
        }

        await using var reader = _services.CreateAsyncScope();
        var found = await reader.ServiceProvider.GetRequiredService<IIdempotencyStore>().FindAsync("k1", CancellationToken.None);
        Assert.NotNull(found);
        Assert.Equal(201, found.StatusCode);
    }

    [Fact]
    public async Task When_another_request_stored_the_key_first_the_change_is_rolled_back_as_key_in_use()
    {
        await using var loser = _services.CreateAsyncScope();
        var (loserUnitOfWork, loserCustomer) = await StageAsync(loser, "k2");

        // The other request commits first, between this one's lookup and its save.
        await using (var winner = _services.CreateAsyncScope())
        {
            var (winnerUnitOfWork, _) = await StageAsync(winner, "k2");
            await winnerUnitOfWork.SaveChangesAsync();
        }

        var error = await Assert.ThrowsAsync<IdempotencyKeyInUseException>(() => loserUnitOfWork.SaveChangesAsync());

        Assert.IsAssignableFrom<DbUpdateException>(error.InnerException);
        Assert.False(await CustomerExistsAsync(loserCustomer.Id));
    }

    [Fact]
    public async Task A_failure_that_is_not_a_duplicate_key_is_not_reported_as_one()
    {
        await using var scope = _services.CreateAsyncScope();
        var (unitOfWork, customer) = await StageAsync(scope, "k3");
        await using (var other = _services.CreateAsyncScope())
        {
            // The same customer id stored by someone else: a duplicate, but not of the idempotency key.
            var context = other.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await other.ServiceProvider.GetRequiredService<ICustomerRepository>().AddAsync(customer);
            await context.SaveChangesAsync();
        }

        var error = await Assert.ThrowsAnyAsync<Exception>(() => unitOfWork.SaveChangesAsync());

        Assert.IsNotType<IdempotencyKeyInUseException>(error);
    }

    [Fact]
    public async Task The_cleanup_deletes_only_keys_past_their_lifetime()
    {
        await using (var scope = _services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            context.IdempotencyKeys.AddRange(
                Record("old", Now.AddHours(-25)), Record("fresh", Now.AddHours(-23)));
            await context.SaveChangesAsync();
        }

        await using var cleanup = _services.CreateAsyncScope();
        var db = cleanup.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var purged = await IdempotencyKeyCleanup.PurgeExpiredAsync(db, TimeSpan.FromHours(24), Now, CancellationToken.None);

        Assert.Equal(1, purged);
        Assert.Equal(["fresh"], await db.IdempotencyKeys.Select(record => record.Key).ToListAsync());
    }
}
