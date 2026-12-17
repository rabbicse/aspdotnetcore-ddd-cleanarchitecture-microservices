using Accounting.Application.IntegrationEvents.Consumed;
using Accounting.Application.UseCases.Journal;
using Accounting.Application.UseCases.Reports;
using Accounting.Domain.Journal;
using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;
using Mehedi.Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Accounting.Infrastructure.IntegrationTests;

/// <summary>Concurrent duplicate delivery, the storyline's reports and concurrent reversals on real PostgreSQL.</summary>
[Collection(PostgresGroup.Name)]
[Trait("Category", "Integration")]
public sealed class IdempotencyTests(PostgresFixture database)
{
    [Fact]
    public async Task The_same_fact_delivered_concurrently_under_many_event_ids_is_posted_once()
    {
        await using var harness = new PostgresHarness(await database.CreateDatabaseAsync());
        var topUpId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        var copies = Enumerable.Range(0, 12)
            .Select(_ => new WalletToppedUpIntegrationEvent(walletId, Guid.NewGuid(), topUpId, 7_000, "BDT", 7_000))
            .ToList();

        // All at once, as several consumer instances after a producer re-published the fact.
        var attempts = await Task.WhenAll(copies.Select(copy => Task.Run(async () =>
        {
            try
            {
                return await harness.DispatchAsync("wallet.events", "wallet.topped-up.v1", copy);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                return (DispatchOutcome?)null; // lost the race on the unique key: the transport retries it
            }
        })));

        // The transport's retry of the losers: each now finds the entry and does nothing.
        foreach (var (copy, outcome) in copies.Zip(attempts))
        {
            if (outcome is null)
            {
                Assert.Equal(DispatchOutcome.Handled, await harness.DispatchAsync("wallet.events", "wallet.topped-up.v1", copy));
            }
        }

        await using var context = harness.CreateDbContext();
        var entry = await context.JournalEntries.Include(e => e.Lines).SingleAsync(e => e.SourceId == topUpId);
        Assert.Equal((7_000L, 2), (entry.Amount, entry.Lines.Count));
        Assert.Equal(1, await context.WalletBalanceReports.CountAsync());
        Assert.Equal(copies.Count, await context.Set<InboxMessage>().CountAsync());
    }

    [Fact]
    public async Task The_storyline_in_any_order_reconciles_cleanly()
    {
        await using var harness = new PostgresHarness(await database.CreateDatabaseAsync());
        var alice = Guid.NewGuid();
        var bob = Guid.NewGuid();
        var transferId = Guid.NewGuid();
        var withdrawalId = Guid.NewGuid();
        var topUp = new WalletToppedUpIntegrationEvent(alice, Guid.NewGuid(), Guid.NewGuid(), 100_000, "BDT", 100_000);

        // Out of order across topics: the payout result first, Wallet's capture before the request.
        await harness.DispatchAsync("wallet.events", "wallet.topped-up.v1", topUp);
        await harness.DispatchAsync("payout.results", "payout.succeeded.v1", new PayoutSucceededIntegrationEvent(Guid.NewGuid(), withdrawalId, 1));
        await harness.DispatchAsync("wallet.events", "wallet.withdrawal-completed.v1",
            new WithdrawalCompletedIntegrationEvent(withdrawalId, alice, Guid.NewGuid(), 20_000, "BDT"));
        await harness.DispatchAsync("payout.requests", "wallet.payout-requested.v1", new PayoutRequestedIntegrationEvent(withdrawalId, alice, 20_000, "BDT"));
        await harness.DispatchAsync("wallet.events", "wallet.transfer-completed.v1",
            new TransferCompletedIntegrationEvent(transferId, alice, Guid.NewGuid(), bob, Guid.NewGuid(), 30_000, "BDT"));
        await harness.DispatchAsync("screening.requests", "wallet.transfer-screening-requested.v1",
            new TransferScreeningRequestedIntegrationEvent(transferId, alice, Guid.NewGuid(), bob, Guid.NewGuid(), 30_000, "BDT"));

        await using var scope = harness.Services.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        var report = await sender.Send(new GetReconciliationQuery());
        var balances = await sender.Send(new GetBalancesQuery(null));

        Assert.True(report.Clean, "The storyline should reconcile cleanly.");
        Assert.True(report.TrialBalance.Balanced);
        Assert.Empty(report.PayoutClearing);
        Assert.Empty(report.OpenHolds);
        Assert.Empty(report.UnsettledPayouts);
        Assert.Equal(1, report.Wallets.WalletsChecked);
        Assert.Equal(80_000, balances.Accounts.Single(a => a.Code == "customer-wallets").Balance);
        Assert.Equal(-20_000, balances.Accounts.Single(a => a.Code == "bank-settlement").Balance);

        var page = await sender.Send(new ListJournalEntriesQuery(new JournalEntryFilter(WalletId: alice, PageSize: 2)));
        Assert.Equal((5, 2), (page.Total, page.Items.Count));
    }

    [Fact]
    public async Task Two_operators_reversing_one_entry_at_once_get_one_reversal()
    {
        await using var harness = new PostgresHarness(await database.CreateDatabaseAsync());
        var topUp = new WalletToppedUpIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 500, "BDT", 500);
        await harness.DispatchAsync("wallet.events", "wallet.topped-up.v1", topUp);
        var entryId = JournalEntry.IdFor(EntryKind.TopUp, topUp.TopUpId);

        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(n => Task.Run(async () =>
        {
            await using var scope = harness.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<ISender>()
                .Send(new ReverseEntryCommand(entryId, $"duplicate top-up ({n})", $"operator-{n}"));
        })));

        Assert.All(results, result => Assert.True(result.IsSuccess, string.Join(" ", result.Errors)));
        Assert.Single(results.Select(result => result.Value.Reversal.Id).Distinct());
        Assert.Single(results, result => result.Value.Created);
        await using var context = harness.CreateDbContext();
        Assert.Equal(1, await context.JournalEntries.CountAsync(e => e.Kind == EntryKind.Reversal));
    }
}
