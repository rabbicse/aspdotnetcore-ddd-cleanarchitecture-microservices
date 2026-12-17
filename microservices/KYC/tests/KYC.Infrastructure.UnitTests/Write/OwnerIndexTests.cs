using KYC.Application.Abstractions;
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
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;

namespace KYC.Infrastructure.UnitTests.Write;

/// <summary>
/// The unique owner index of the live customers (one customer per user) through the real unit of work, on SQLite:
/// a second live customer for an owner is refused as <see cref="OwnerAlreadyHasCustomerException"/> with nothing saved,
/// and a deleted customer frees its owner. The real providers are covered by the integration tests.
/// </summary>
public sealed class OwnerIndexTests : IAsyncLifetime
{
    private readonly SqliteConnection _keepAlive = new($"Data Source=kyc-owner-{Guid.NewGuid():N};Mode=Memory;Cache=Shared");
    private ServiceProvider _services = null!;

    /// <summary>SQLite reports the columns, not the index: <c>UNIQUE constraint failed: Customer.OwnerId</c>.</summary>
    private sealed class SqliteUniqueViolationDetector : IUniqueViolationDetector
    {
        public bool IsUniqueViolation(DbUpdateException exception, string indexName) =>
            exception.InnerException is SqliteException { SqliteErrorCode: 19, SqliteExtendedErrorCode: 2067 } error
            && error.Message.Contains("Customer.OwnerId", StringComparison.Ordinal);
    }

    public async Task InitializeAsync()
    {
        await _keepAlive.OpenAsync();
        var services = new ServiceCollection().AddLogging();
        services.AddEventBus(bus => bus.AddEventsFromAssembly(typeof(KycTopics).Assembly));
        services.AddWriteStore(options => options.UseSqlite(_keepAlive.ConnectionString));
        services.Replace(ServiceDescriptor.Singleton<IUniqueViolationDetector, SqliteUniqueViolationDetector>());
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

    private static Customer NewCustomer(string? owner) => Customer.Register(
        PersonName.Create("Ada", "Lovelace"), DateOfBirth.Create(new DateOnly(1990, 5, 17), TimeProvider.System), null,
        TimeProvider.System, owner);

    private async Task<Customer> SaveAsync(string? owner)
    {
        await using var scope = _services.CreateAsyncScope();
        var customer = NewCustomer(owner);
        await scope.ServiceProvider.GetRequiredService<ICustomerRepository>().AddAsync(customer);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        return customer;
    }

    private async Task<int> LiveCustomersOfAsync(string owner)
    {
        await using var scope = _services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Customers
            .CountAsync(customer => customer.OwnerId == owner);
    }

    [Fact]
    public async Task A_second_live_customer_for_an_owner_is_refused_and_nothing_of_it_is_saved()
    {
        await SaveAsync("user-1");

        await Assert.ThrowsAsync<OwnerAlreadyHasCustomerException>(() => SaveAsync("user-1"));

        Assert.Equal(1, await LiveCustomersOfAsync("user-1"));
        await using var scope = _services.CreateAsyncScope();
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>()
            .Set<Mehedi.EventBus.Outbox.OutboxMessage>().CountAsync());
    }

    [Fact]
    public async Task A_deleted_customer_frees_its_owner_to_register_again()
    {
        var first = await SaveAsync("user-2");
        await using (var scope = _services.CreateAsyncScope())
        {
            var customer = await scope.ServiceProvider.GetRequiredService<ICustomerRepository>().GetByIdAsync(first.Id);
            customer!.Delete(TimeProvider.System);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        await SaveAsync("user-2");

        Assert.Equal(1, await LiveCustomersOfAsync("user-2"));
    }

    [Fact]
    public async Task Customers_without_an_owner_are_not_limited()
    {
        await SaveAsync(null);
        await SaveAsync(null);
    }
}
