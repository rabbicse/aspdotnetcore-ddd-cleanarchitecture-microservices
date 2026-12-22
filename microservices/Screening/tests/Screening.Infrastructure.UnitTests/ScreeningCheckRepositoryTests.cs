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
            Guid.CreateVersion7(), customerId, ScreenedName.From(firstName, lastName), DemoSanctions.Candidates,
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
            Guid.CreateVersion7(), Guid.NewGuid(), sender, Guid.NewGuid(), Money.Create(100, "BDT"), null, null, Guid.NewGuid(), At, At);
        await SaveAsync(store, transfer);

        await using var scope = store.CreateScope();
        var repository = new ScreeningCheckRepository(scope.ServiceProvider.GetRequiredService<ScreeningDbContext>());

        Assert.Equal(transfer.Id, (await repository.FindByTransferAsync(transfer.TransferId!.Value))?.Id);
        Assert.Single(await repository.ListForTransferAsync(transfer.TransferId.Value, 50));
        Assert.Null(await repository.FindLatestForCustomerAsync(sender));
    }

    [Fact]
    public async Task Only_the_customers_own_checks_that_still_hold_a_name_are_listed_for_erasure()
    {
        await using var store = new TestWriteStore(new ScreeningIntegrationEventMapper());
        var customerId = Guid.NewGuid();
        var holding = Customer(customerId, "Ivan", "Sanctioned", At);
        var erased = Customer(customerId, "Ivan", "Rahman", At.AddMinutes(1));
        erased.ForgetName(At.AddDays(1));
        var someoneElse = Customer(Guid.NewGuid(), "Rahim", "Uddin", At);
        var transfer = ScreeningCheck.ScreenTransfer(
            Guid.CreateVersion7(), Guid.NewGuid(), customerId, Guid.NewGuid(), Money.Create(100, "BDT"), null, null, Guid.NewGuid(), At, At);
        await SaveAsync(store, holding, erased, someoneElse, transfer);

        await using var scope = store.CreateScope();
        var repository = new ScreeningCheckRepository(scope.ServiceProvider.GetRequiredService<ScreeningDbContext>());

        Assert.Equal(holding.Id, Assert.Single(await repository.ListCustomerChecksHoldingNameAsync(customerId)).Id);
        Assert.Empty(await repository.ListCustomerChecksHoldingNameAsync(Guid.NewGuid()));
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
            Guid.CreateVersion7(), transferId, Guid.NewGuid(), Guid.NewGuid(), Money.Create(100, "BDT"), null, null, Guid.NewGuid(), At, At);
        await SaveAsync(store, Transfer());
        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(store, Transfer()));
    }

    [Fact]
    public async Task A_second_check_of_the_same_customer_details_version_is_refused_by_the_database()
    {
        await using var store = new TestWriteStore(new ScreeningIntegrationEventMapper());
        var customerId = Guid.NewGuid();
        await SaveAsync(store, Customer(customerId, "Rahim", "Uddin", At));

        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(store, Customer(customerId, "Rahim", "Uddin", At)));
        await SaveAsync(store, Customer(customerId, "Rahim", "Uddin", At.AddMicroseconds(1))); // a newer version
    }

    [Fact]
    public async Task The_latest_check_is_the_newest_details_version_not_the_latest_screened()
    {
        await using var store = new TestWriteStore(new ScreeningIntegrationEventMapper());
        var customerId = Guid.NewGuid();
        // Screened in the wrong order (before the version rule): the newer version first.
        var newer = ScreeningCheck.ScreenCustomer(
            Guid.CreateVersion7(), customerId, ScreenedName.From("Ivan", "Rahman"), DemoSanctions.Candidates,
            Guid.NewGuid(), At.AddMinutes(1), At.AddMinutes(2));
        var older = ScreeningCheck.ScreenCustomer(
            Guid.CreateVersion7(), customerId, ScreenedName.From("Ivan", "Sanctioned"), DemoSanctions.Candidates,
            Guid.NewGuid(), At, At.AddMinutes(3));
        await SaveAsync(store, newer, older);

        await using var scope = store.CreateScope();
        var repository = new ScreeningCheckRepository(scope.ServiceProvider.GetRequiredService<ScreeningDbContext>());
        Assert.Equal(newer.Id, (await repository.FindLatestForCustomerAsync(customerId))?.Id);
    }

    [Fact]
    public async Task A_resent_result_still_waiting_in_the_outbox_is_left_alone()
    {
        await using var store = new TestWriteStore(new ScreeningIntegrationEventMapper());
        var check = ScreeningCheck.ScreenTransfer(
            Guid.CreateVersion7(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Money.Create(100, "BDT"), null, null, Guid.NewGuid(), At, At);
        await SaveAsync(store, check);

        await ResendAsync(store, check.Id);

        await using var scope = store.CreateScope();
        var message = Assert.Single(await scope.ServiceProvider.GetRequiredService<ScreeningDbContext>().Set<OutboxMessage>().ToListAsync());
        Assert.Equal(check.Id, message.Id);
        Assert.Null(message.PublishedOnUtc);
    }

    [Fact]
    public async Task A_resent_result_already_published_is_queued_again_under_the_same_event_id()
    {
        await using var store = new TestWriteStore(new ScreeningIntegrationEventMapper());
        var check = ScreeningCheck.ScreenTransfer(
            Guid.CreateVersion7(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Money.Create(5_000_001, "BDT"), null, null, Guid.NewGuid(), At, At);
        await SaveAsync(store, check);
        string payload;
        await using (var scope = store.CreateScope())
        {
            var message = await scope.ServiceProvider.GetRequiredService<ScreeningDbContext>().Set<OutboxMessage>().SingleAsync();
            message.PublishedOnUtc = At.AddSeconds(1);
            message.Attempts = 1;
            payload = message.Payload;
            await scope.ServiceProvider.GetRequiredService<ScreeningDbContext>().SaveChangesAsync();
        }

        await ResendAsync(store, check.Id);

        await using (var scope = store.CreateScope())
        {
            var message = Assert.Single(await scope.ServiceProvider.GetRequiredService<ScreeningDbContext>().Set<OutboxMessage>().ToListAsync());
            Assert.Equal(check.Id, message.Id);
            Assert.Null(message.PublishedOnUtc);
            Assert.Null(message.DeadLetteredOnUtc);
            Assert.Equal(0, message.Attempts);
            Assert.Equal(payload, message.Payload); // the same result, byte for byte
            Assert.Contains($"\"eventId\":\"{check.Id}\"", message.Payload, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_resent_result_whose_outbox_row_was_cleaned_up_is_staged_anew()
    {
        await using var store = new TestWriteStore(new ScreeningIntegrationEventMapper());
        var check = ScreeningCheck.ScreenTransfer(
            Guid.CreateVersion7(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Money.Create(100, "BDT"), null, null, Guid.NewGuid(), At, At);
        await SaveAsync(store, check);
        await using (var scope = store.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<ScreeningDbContext>();
            dbContext.RemoveRange(await dbContext.Set<OutboxMessage>().ToListAsync());
            await dbContext.SaveChangesAsync();
        }

        await ResendAsync(store, check.Id);

        await using (var scope = store.CreateScope())
        {
            var message = Assert.Single(await scope.ServiceProvider.GetRequiredService<ScreeningDbContext>().Set<OutboxMessage>().ToListAsync());
            Assert.Equal(check.Id, message.Id);
            Assert.Equal("screening.transfer-cleared.v1", message.EventName);
        }
    }

    private static async Task ResendAsync(TestWriteStore store, Guid checkId)
    {
        await using var scope = store.CreateScope();
        var check = await scope.ServiceProvider.GetRequiredService<ScreeningDbContext>().Set<ScreeningCheck>().SingleAsync(c => c.Id == checkId);
        check.ResendResult();
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }
}
