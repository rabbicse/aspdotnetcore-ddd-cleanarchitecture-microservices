using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Payout.Application.IntegrationEvents.Consumed;
using Payout.Application.UseCases.Payouts.Processing;
using Payout.Domain.Payouts;
using Payout.Infrastructure.Persistence;
using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;

namespace Payout.Infrastructure.IntegrationTests;

/// <summary>Status change and integration event in one transaction; the consumer in the inbox transaction.</summary>
[Collection(PostgresGroup.Name)]
[Trait("Category", "Integration")]
public sealed class PayoutOutboxTests(PostgresFixture database) : IAsyncLifetime
{
    public Task InitializeAsync() => database.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task The_outcome_and_its_outbox_row_are_committed_together()
    {
        await using var harness = new PostgresHarness(database, new HookedBank());
        var withdrawalId = Guid.NewGuid();
        var requested = await harness.RequestAsync(withdrawalId: withdrawalId);

        Assert.Equal([PayoutAttemptOutcome.Succeeded], await harness.Processor("processor-a").ProcessDueAsync(CancellationToken.None));

        var payout = await harness.LoadAsync(requested.PayoutId);
        Assert.Equal((PayoutStatus.Succeeded, 1), (payout.Status, payout.Attempts));
        var message = Assert.Single(await harness.OutboxAsync());
        Assert.Equal(("payout.results", withdrawalId.ToString(), "payout.succeeded.v1"), (message.Topic, message.Key, message.EventName));
        Assert.Contains(requested.PayoutId.ToString(), message.Payload, StringComparison.Ordinal);

        // The lease is released with the outcome.
        await using var dbContext = database.CreateDbContext();
        var lease = await dbContext.Database
            .SqlQuery<Guid?>($"SELECT lease_token AS \"Value\" FROM payouts WHERE id = {requested.PayoutId}")
            .SingleAsync();
        Assert.Null(lease);
    }

    [Fact]
    public async Task When_the_lease_is_lost_neither_the_outcome_nor_its_event_is_saved()
    {
        // While the bank call is in flight, another processor takes the payout over (its lease token replaces ours).
        var bank = new HookedBank(async request =>
        {
            await using var connection = new NpgsqlConnection(database.ConnectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(
                "UPDATE payouts SET lease_token = gen_random_uuid(), locked_by = 'processor-b' WHERE id = @id", connection);
            command.Parameters.AddWithValue("id", request.IdempotencyKey);
            await command.ExecuteNonQueryAsync();
        });
        await using var harness = new PostgresHarness(database, bank);
        var requested = await harness.RequestAsync();

        var outcomes = await harness.Processor("processor-a").ProcessDueAsync(CancellationToken.None);

        Assert.Equal([PayoutAttemptOutcome.LeaseLost], outcomes);
        var payout = await harness.LoadAsync(requested.PayoutId);
        Assert.Equal((PayoutStatus.Pending, 1, (string?)null), (payout.Status, payout.Attempts, payout.BankReference));
        Assert.Empty(await harness.OutboxAsync()); // rolled back with the status change
    }

    [Fact]
    public async Task A_consumed_request_is_stored_in_the_inbox_transaction_and_is_idempotent_on_the_withdrawal()
    {
        await using var harness = new PostgresHarness(database, new HookedBank());
        var withdrawalId = Guid.NewGuid();
        var first = new PayoutRequestedIntegrationEvent(withdrawalId, Guid.NewGuid(), 10_000, "BDT", "OK-inbox");
        var duplicate = new PayoutRequestedIntegrationEvent(withdrawalId, Guid.NewGuid(), 10_000, "BDT", "OK-inbox");

        Assert.Equal(DispatchOutcome.Handled, await harness.DispatchAsync("wallet.payout-requested.v1", first));
        await harness.DispatchAsync("wallet.payout-requested.v1", first); // redelivery: the inbox skips it
        Assert.Equal(DispatchOutcome.Handled, await harness.DispatchAsync("wallet.payout-requested.v1", duplicate));

        await using var dbContext = database.CreateDbContext();
        var payout = Assert.Single(await dbContext.Payouts.AsNoTracking().ToListAsync());
        Assert.Equal((withdrawalId, PayoutStatus.Pending), (payout.WithdrawalId, payout.Status));
        Assert.Equal(2, await dbContext.Set<InboxMessage>().CountAsync());
    }

    [Fact]
    public async Task The_database_refuses_a_second_payout_for_a_withdrawal()
    {
        await using var harness = new PostgresHarness(database, new HookedBank());
        var withdrawalId = Guid.NewGuid();
        await harness.RequestAsync(withdrawalId: withdrawalId);

        await using var scope = harness.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<PayoutDbContext>();
        dbContext.Payouts.Add(Domain.Payouts.Payout.Request(
            Guid.NewGuid(), withdrawalId, Guid.NewGuid(), 1, "BDT", "OK-race", harness.Now));

        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => dbContext.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(exception.InnerException).SqlState);
    }
}
