using Mehedi.Core.SharedKernel;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Screening.Application.IntegrationEvents;
using Screening.Domain.ScreeningChecks;
using Screening.Infrastructure.Persistence;

namespace Screening.Infrastructure.UnitTests;

/// <summary>The repository, the reader and the real mapper against the write model on SQLite.</summary>
public class ScreeningCheckRepositoryTests
{
    private static readonly DateTime At = new(2026, 12, 16, 9, 0, 0, DateTimeKind.Utc);

    private static ScreeningCheck Customer(Guid customerId, string firstName, string lastName, DateTime at, Guid? eventId = null) =>
        ScreeningCheck.ScreenCustomer(
            Guid.CreateVersion7(), customerId, ScreenedName.From(firstName, lastName), SanctionsList.Fictional,
            eventId ?? Guid.NewGuid(), at, at);

    private static async Task SaveAsync(TestWriteStore store, params ScreeningCheck[] checks)
    {
        await using var scope = store.CreateScope();
        var repository = new ScreeningCheckRepository(scope.ServiceProvider.GetRequiredService<ScreeningDbContext>());
        foreach (var check in checks)
        {
            repository.Add(check);
        }

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    [Fact]
    public async Task A_saved_check_stages_its_result_in_the_outbox()
    {
        await using var store = new TestWriteStore(new ScreeningIntegrationEventMapper());
        var customerId = Guid.NewGuid();

        await SaveAsync(store, Customer(customerId, "Ivan", "Sanctioned", At));

        await using var scope = store.CreateScope();
        var message = Assert.Single(await scope.ServiceProvider.GetRequiredService<ScreeningDbContext>().Set<OutboxMessage>().ToListAsync());
        Assert.Equal("screening.results", message.Topic);
        Assert.Equal(customerId.ToString(), message.Key);
        Assert.Equal("screening.customer-flagged.v1", message.EventName);
    }

    [Fact]
    public async Task The_latest_customer_check_wins()
    {
        await using var store = new TestWriteStore(new ScreeningIntegrationEventMapper());
        var customerId = Guid.NewGuid();
        var flagged = Customer(customerId, "Ivan", "Sanctioned", At);
        var cleared = Customer(customerId, "Ivan", "Rahman", At.AddMinutes(1));
        await SaveAsync(store, flagged, cleared);

        await using var scope = store.CreateScope();
        var repository = new ScreeningCheckRepository(scope.ServiceProvider.GetRequiredService<ScreeningDbContext>());

        var latest = await repository.FindLatestForCustomerAsync(customerId);
        Assert.Equal(cleared.Id, latest?.Id);
        Assert.Null(await repository.FindLatestForCustomerAsync(Guid.NewGuid()));
        Assert.Equal(flagged.Id, (await repository.FindBySourceEventAsync(flagged.SourceEventId))?.Id);
        Assert.Equal([cleared.Id, flagged.Id], (await repository.ListForCustomerAsync(customerId, 50)).Select(c => c.Id));
        Assert.Single(await repository.ListForCustomerAsync(customerId, 1));
        Assert.Equal(cleared.Id, (await repository.GetAsync(cleared.Id))?.Id);
        Assert.Null(await repository.GetAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Transfer_checks_are_found_by_transfer_and_never_count_as_customer_checks()
    {
        await using var store = new TestWriteStore(new ScreeningIntegrationEventMapper());
        var sender = Guid.NewGuid();
        var transfer = ScreeningCheck.ScreenTransfer(
            Guid.CreateVersion7(), Guid.NewGuid(), sender, Guid.NewGuid(), 100, "BDT", false, false, Guid.NewGuid(), At, At);
        await SaveAsync(store, transfer);

        await using var scope = store.CreateScope();
        var repository = new ScreeningCheckRepository(scope.ServiceProvider.GetRequiredService<ScreeningDbContext>());

        Assert.Equal(transfer.Id, (await repository.FindByTransferAsync(transfer.TransferId!.Value))?.Id);
        Assert.Single(await repository.ListForTransferAsync(transfer.TransferId.Value, 50));
        Assert.Null(await repository.FindLatestForCustomerAsync(sender));
    }

    [Fact]
    public async Task A_second_check_for_the_same_event_or_transfer_is_refused_by_the_database()
    {
        await using var store = new TestWriteStore(new ScreeningIntegrationEventMapper());
        var eventId = Guid.NewGuid();
        await SaveAsync(store, Customer(Guid.NewGuid(), "Rahim", "Uddin", At, eventId));

        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(store, Customer(Guid.NewGuid(), "Rahim", "Uddin", At, eventId)));

        var transferId = Guid.NewGuid();
        ScreeningCheck Transfer() => ScreeningCheck.ScreenTransfer(
            Guid.CreateVersion7(), transferId, Guid.NewGuid(), Guid.NewGuid(), 100, "BDT", false, false, Guid.NewGuid(), At, At);
        await SaveAsync(store, Transfer());
        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(store, Transfer()));
    }
}
