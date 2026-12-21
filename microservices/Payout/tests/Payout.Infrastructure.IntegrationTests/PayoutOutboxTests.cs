using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Payout.Application.IntegrationEvents.Consumed;
using Payout.Application.UseCases.Payouts.Processing;
using Payout.Domain.Payouts;
using Payout.Domain.SeedWork;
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
    public async Task The_attempt_and_its_bank_request_then_the_outcome_and_its_result_are_committed_together()
    {
        await using var harness = new PostgresHarness(database);
        var withdrawalId = Guid.NewGuid();
        var requested = await harness.RequestAsync(withdrawalId: withdrawalId);

        Assert.Equal([PayoutAttemptOutcome.Requested], await harness.Processor("processor-a").ProcessDueAsync(CancellationToken.None));
        var request = Assert.Single(await harness.OutboxAsync());
        Assert.Equal(("partners.bank-payment-requests", requested.PayoutId.ToString(), "payout.bank-payment-requested.v1"),
            (request.Topic, request.Key, request.EventName));
        Assert.Equal(1, (await harness.LoadAsync(requested.PayoutId)).Attempts);

        await harness.AnswerAsync(requested.PayoutId, 1, BankOutcome.Accepted);

        var payout = await harness.LoadAsync(requested.PayoutId);
        Assert.Equal((PayoutStatus.Succeeded, 1), (payout.Status, payout.Attempts));
        var message = Assert.Single(await harness.OutboxAsync(), m => m.Topic == "payout.results");
        Assert.Equal((withdrawalId.ToString(), "payout.succeeded.v1"), (message.Key, message.EventName));
        Assert.Contains(requested.PayoutId.ToString(), message.Payload, StringComparison.Ordinal);

        // No processor holds a lease once the answer is recorded.
        await using var dbContext = database.CreateDbContext();
        var lease = await dbContext.Database
            .SqlQuery<Guid?>($"SELECT lease_token AS \"Value\" FROM payouts WHERE id = {requested.PayoutId}")
            .SingleAsync();
        Assert.NotNull(lease); // fenced: a new token no processor holds
        var lockedUntil = await dbContext.Database
            .SqlQuery<DateTime?>($"SELECT locked_until AS \"Value\" FROM payouts WHERE id = {requested.PayoutId}")
            .SingleAsync();
        Assert.Null(lockedUntil);
    }

    [Fact]
    public async Task When_the_lease_is_lost_neither_the_attempt_nor_its_request_is_saved()
    {
        await using var harness = new PostgresHarness(database);
        var requested = await harness.RequestAsync();
        var claim = Assert.Single(await harness.ClaimAsync("processor-a", 10));

        await using var scope = harness.Services.CreateAsyncScope();
        var claims = scope.ServiceProvider.GetRequiredService<IPayoutClaimStore>();
        var payout = await claims.LoadClaimedAsync(claim, CancellationToken.None);
        Assert.NotNull(payout);

        // Meanwhile another processor takes the payout over (its lease token replaces ours).
        await using (var connection = new NpgsqlConnection(database.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(
                "UPDATE payouts SET lease_token = gen_random_uuid(), locked_by = 'processor-b' WHERE id = @id", connection);
            command.Parameters.AddWithValue("id", requested.PayoutId);
            await command.ExecuteNonQueryAsync();
        }

        Assert.Equal(PayoutAdvance.Requested, payout.Advance(harness.Now, PayoutRetryPolicy.Default, TimeSpan.FromSeconds(30), 0));
        claims.Release(payout);
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() =>
            scope.ServiceProvider.GetRequiredService<Mehedi.Core.SharedKernel.IUnitOfWork>().SaveChangesAsync());

        var stored = await harness.LoadAsync(requested.PayoutId);
        Assert.Equal((PayoutStatus.Pending, 0), (stored.Status, stored.Attempts));
        Assert.Empty(await harness.OutboxAsync()); // rolled back with the attempt
    }

    [Fact]
    public async Task A_consumed_request_is_stored_in_the_inbox_transaction_and_is_idempotent_on_the_withdrawal()
    {
        await using var harness = new PostgresHarness(database);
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
        await using var harness = new PostgresHarness(database);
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
