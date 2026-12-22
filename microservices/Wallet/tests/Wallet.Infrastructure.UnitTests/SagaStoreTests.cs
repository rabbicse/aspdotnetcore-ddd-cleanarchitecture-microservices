using System.Diagnostics.Metrics;
using Mehedi.Core.SharedKernel;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Wallet.Application.Abstractions;
using Wallet.Application.IntegrationEvents;
using Wallet.Application.Sagas;
using Wallet.Domain.Customers;
using Wallet.Domain.Ledger;
using Wallet.Domain.TopUps;
using Wallet.Domain.Transfers;
using Wallet.Domain.Wallets;
using Wallet.Domain.Withdrawals;
using Wallet.Infrastructure.Monitoring;
using Wallet.Infrastructure.Persistence;

namespace Wallet.Infrastructure.UnitTests;

/// <summary>
/// The asynchronous top-up and the saga supervision on the real model (SQLite): the charge request and the decline in
/// the outbox, the timed-out transfer lookup, and the stuck top-up / withdrawal counts behind the gauges.
/// </summary>
public class SagaStoreTests
{
    private static readonly DateTime Now = new(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task A_top_up_is_stored_with_its_charge_request_in_the_outbox_then_credited_with_its_posting()
    {
        await using var store = new TestWriteStore(new WalletIntegrationEventMapper());
        var walletId = await OpenWalletAsync(store);
        var clock = new FixedClock(Now);
        Guid topUpId;
        await using (var scope = store.CreateScope())
        {
            var wallet = await Wallets(scope).GetAsync(walletId, CancellationToken.None);
            var topUp = TopUp.Request(Guid.NewGuid(), wallet!, Money.Of(5_000), clock);
            TopUps(scope).Add(topUp);
            await UnitOfWork(scope).SaveChangesAsync();
            topUpId = topUp.Id;
        }

        await using (var scope = store.CreateScope())
        {
            var request = await Outbox(scope).SingleAsync(message => message.EventName == "wallet.card-charge-requested.v1");
            Assert.Equal("partners.card-charge-requests", request.Topic);
            Assert.Equal(topUpId.ToString(), request.Key);
            Assert.Contains($"\"topUpId\":\"{topUpId}\"", request.Payload, StringComparison.Ordinal);
            Assert.Equal(0, (await Wallets(scope).GetAsync(walletId, CancellationToken.None))!.Balance.MinorUnits);

            var topUp = await TopUps(scope).GetAsync(topUpId, CancellationToken.None);
            var wallet = await Wallets(scope).GetAsync(walletId, CancellationToken.None);
            scope.ServiceProvider.GetRequiredService<ILedger>().Append(topUp!.Complete(wallet!, Money.Of(5_000), "fake-card-1", clock).Posting!);
            await UnitOfWork(scope).SaveChangesAsync();
        }

        await using var read = store.CreateScope();
        var saved = await TopUps(read).GetAsync(topUpId, CancellationToken.None);
        Assert.Equal(TopUpStatus.Completed, saved!.Status);
        Assert.Equal("fake-card-1", saved.CardReference);
        Assert.Equal(5_000, (await Wallets(read).GetAsync(walletId, CancellationToken.None))!.Balance.MinorUnits);
        Assert.Equal(2, await Db(read).Set<LedgerEntry>().CountAsync(entry => entry.PostingId == topUpId));
        Assert.True(await Outbox(read).AnyAsync(message => message.EventName == "wallet.topped-up.v1"));
    }

    [Fact]
    public async Task A_declined_top_up_stages_wallet_top_up_declined_and_credits_nothing()
    {
        await using var store = new TestWriteStore(new WalletIntegrationEventMapper());
        var walletId = await OpenWalletAsync(store);
        var clock = new FixedClock(Now);
        await using (var scope = store.CreateScope())
        {
            var wallet = await Wallets(scope).GetAsync(walletId, CancellationToken.None);
            var topUp = TopUp.Request(Guid.NewGuid(), wallet!, Money.Of(5_000), clock);
            topUp.Decline("card-declined", clock);
            TopUps(scope).Add(topUp);
            await UnitOfWork(scope).SaveChangesAsync();
        }

        await using var read = store.CreateScope();
        var declined = await Outbox(read).SingleAsync(message => message.EventName == "wallet.top-up-declined.v1");
        Assert.Equal("wallet.events", declined.Topic);
        Assert.Equal(walletId.ToString(), declined.Key);
        Assert.Contains("\"reasonCode\":\"card-declined\"", declined.Payload, StringComparison.Ordinal);
        Assert.Equal(0, (await Wallets(read).GetAsync(walletId, CancellationToken.None))!.Balance.MinorUnits);
    }

    [Fact]
    public async Task Only_transfers_still_in_screening_and_old_enough_are_found_for_the_timeout_oldest_first()
    {
        await using var store = new TestWriteStore(new WalletIntegrationEventMapper());
        var senderId = await OpenWalletAsync(store, balance: 100_000);
        var recipientId = await OpenWalletAsync(store);
        var old = await RequestTransferAsync(store, senderId, recipientId, Now.AddMinutes(-20));
        var older = await RequestTransferAsync(store, senderId, recipientId, Now.AddMinutes(-30));
        var fresh = await RequestTransferAsync(store, senderId, recipientId, Now.AddMinutes(-1));
        var finished = await RequestTransferAsync(store, senderId, recipientId, Now.AddMinutes(-40));
        await using (var scope = store.CreateScope())
        {
            var transfer = await Transfers(scope).GetAsync(finished, CancellationToken.None);
            var sender = await Wallets(scope).GetAsync(senderId, CancellationToken.None);
            transfer!.Reject(sender!, "amount-over-limit", new FixedClock(Now));
            await UnitOfWork(scope).SaveChangesAsync();
        }

        await using var read = store.CreateScope();
        var due = await Transfers(read).FindWaitingSinceAsync(Now.AddMinutes(-10), 10, CancellationToken.None);
        var firstOnly = await Transfers(read).FindWaitingSinceAsync(Now.AddMinutes(-10), 1, CancellationToken.None);

        Assert.Equal([older, old], due);
        Assert.Equal([older], firstOnly);
        Assert.DoesNotContain(fresh, due);
    }

    [Fact]
    public async Task Only_pending_top_ups_asked_for_long_enough_ago_and_below_the_limit_are_found_for_a_resend_oldest_first()
    {
        await using var store = new TestWriteStore(new WalletIntegrationEventMapper());
        var walletId = await OpenWalletAsync(store);
        Guid old, older, fresh, finished, resentRecently, exhausted;
        await using (var scope = store.CreateScope())
        {
            var wallet = await Wallets(scope).GetAsync(walletId, CancellationToken.None);
            TopUp Add(DateTime at)
            {
                var topUp = TopUp.Request(Guid.NewGuid(), wallet!, Money.Of(100), new FixedClock(at));
                TopUps(scope).Add(topUp);
                return topUp;
            }

            old = Add(Now.AddMinutes(-10)).Id;
            older = Add(Now.AddMinutes(-20)).Id;
            fresh = Add(Now.AddMinutes(-1)).Id;
            var done = Add(Now.AddMinutes(-30));
            done.Decline("card-declined", new FixedClock(Now));
            finished = done.Id;
            var recent = Add(Now.AddMinutes(-40));
            recent.RequestChargeAgain(TimeSpan.FromMinutes(5), 3, new FixedClock(Now.AddMinutes(-2)));
            resentRecently = recent.Id;
            var limit = Add(Now.AddMinutes(-50));
            limit.RequestChargeAgain(TimeSpan.FromMinutes(5), 1, new FixedClock(Now.AddMinutes(-45)));
            exhausted = limit.Id;
            await UnitOfWork(scope).SaveChangesAsync();
        }

        await using var read = store.CreateScope();
        var due = await TopUps(read).FindChargeRequestsDueAsync(Now.AddMinutes(-5), 1, 10, CancellationToken.None);
        var firstOnly = await TopUps(read).FindChargeRequestsDueAsync(Now.AddMinutes(-5), 1, 1, CancellationToken.None);
        var saved = await TopUps(read).GetAsync(exhausted, CancellationToken.None);

        Assert.Equal([older, old], due);
        Assert.Equal([older], firstOnly);
        Assert.DoesNotContain(fresh, due);
        Assert.DoesNotContain(finished, due);
        Assert.DoesNotContain(resentRecently, due);
        Assert.DoesNotContain(exhausted, due);
        Assert.Equal(1, saved!.ChargeResends);
        Assert.Equal(Now.AddMinutes(-45), saved.ChargeResentOn);
    }

    [Fact]
    public async Task A_charge_asked_for_again_stages_another_card_charge_request_for_the_same_top_up()
    {
        await using var store = new TestWriteStore(new WalletIntegrationEventMapper());
        var walletId = await OpenWalletAsync(store);
        Guid topUpId;
        await using (var scope = store.CreateScope())
        {
            var wallet = await Wallets(scope).GetAsync(walletId, CancellationToken.None);
            var topUp = TopUp.Request(Guid.NewGuid(), wallet!, Money.Of(5_000), new FixedClock(Now.AddMinutes(-6)));
            TopUps(scope).Add(topUp);
            await UnitOfWork(scope).SaveChangesAsync();
            topUpId = topUp.Id;
        }

        await using (var scope = store.CreateScope())
        {
            var topUp = await TopUps(scope).GetAsync(topUpId, CancellationToken.None);
            Assert.Equal(ChargeResendOutcome.Sent, topUp!.RequestChargeAgain(TimeSpan.FromMinutes(5), 3, new FixedClock(Now)));
            await UnitOfWork(scope).SaveChangesAsync();
        }

        await using var read = store.CreateScope();
        var requests = await Outbox(read).Where(message => message.EventName == "wallet.card-charge-requested.v1").ToListAsync();
        Assert.Equal(2, requests.Count);
        Assert.All(requests, request => Assert.Equal(topUpId.ToString(), request.Key));
        Assert.NotEqual(requests[0].Id, requests[1].Id);
        var saved = await TopUps(read).GetAsync(topUpId, CancellationToken.None);
        Assert.Equal(TopUpStatus.Pending, saved!.Status);
        Assert.Equal(1, saved.ChargeResends);
        Assert.Equal(1, saved.Version);
    }

    [Fact]
    public async Task The_owners_wallet_is_the_live_one_active_first_never_a_closed_one()
    {
        await using var store = new TestWriteStore(new WalletIntegrationEventMapper());
        var closed = await OpenOwnedWalletAsync(store, "chabi-user-1", Now.AddDays(-3));
        var suspended = await OpenOwnedWalletAsync(store, "chabi-user-1", Now.AddDays(-1));
        var active = await OpenOwnedWalletAsync(store, "chabi-user-1", Now.AddDays(-2));
        await using (var scope = store.CreateScope())
        {
            (await Wallets(scope).GetAsync(closed, CancellationToken.None))!.Close(TimeProvider.System);
            (await Wallets(scope).GetAsync(suspended, CancellationToken.None))!.Suspend(WalletAccount.KycPendingReason, TimeProvider.System);
            await UnitOfWork(scope).SaveChangesAsync();
        }

        await using (var read = store.CreateScope())
        {
            Assert.Equal(active, (await Reads(read).GetWalletByOwnerAsync("chabi-user-1", CancellationToken.None))!.Id);
        }

        await using (var scope = store.CreateScope())
        {
            (await Wallets(scope).GetAsync(active, CancellationToken.None))!.Close(TimeProvider.System);
            await UnitOfWork(scope).SaveChangesAsync();
        }

        await using (var read = store.CreateScope())
        {
            Assert.Equal(suspended, (await Reads(read).GetWalletByOwnerAsync("chabi-user-1", CancellationToken.None))!.Id);
        }

        await using (var scope = store.CreateScope())
        {
            (await Wallets(scope).GetAsync(suspended, CancellationToken.None))!.Close(TimeProvider.System);
            await UnitOfWork(scope).SaveChangesAsync();
        }

        await using var last = store.CreateScope();
        Assert.Null(await Reads(last).GetWalletByOwnerAsync("chabi-user-1", CancellationToken.None));
    }

    [Fact]
    public async Task The_monitor_counts_pending_and_stuck_top_ups_and_withdrawals_and_reports_them_as_gauges()
    {
        await using var store = new TestWriteStore(new WalletIntegrationEventMapper());
        var walletId = await OpenWalletAsync(store, balance: 100_000);
        await using (var scope = store.CreateScope())
        {
            var wallet = await Wallets(scope).GetAsync(walletId, CancellationToken.None);
            TopUps(scope).Add(TopUp.Request(Guid.NewGuid(), wallet!, Money.Of(100), new FixedClock(Now.AddMinutes(-6)))); // stuck
            TopUps(scope).Add(TopUp.Request(Guid.NewGuid(), wallet!, Money.Of(100), new FixedClock(Now.AddMinutes(-1))));
            var done = TopUp.Request(Guid.NewGuid(), wallet!, Money.Of(100), new FixedClock(Now.AddHours(-2)));
            done.Decline("card-declined", new FixedClock(Now));
            TopUps(scope).Add(done);
            var withdrawals = scope.ServiceProvider.GetRequiredService<IWithdrawalRepository>();
            withdrawals.Add(Withdrawal.Request(Guid.NewGuid(), wallet!, Money.Of(100), "OK-1", new FixedClock(Now.AddMinutes(-45)))); // stuck
            withdrawals.Add(Withdrawal.Request(Guid.NewGuid(), wallet!, Money.Of(100), "OK-2", new FixedClock(Now.AddMinutes(-5))));
            await UnitOfWork(scope).SaveChangesAsync();
        }

        var clock = new FixedClock(Now);
        var options = Options.Create(new SagaOptions());
        using var meters = new TestMeterFactory();
        using var monitor = new PendingSagaMonitor(
            store.Services.GetRequiredService<IServiceScopeFactory>(), options, meters, clock, NullLogger<PendingSagaMonitor>.Instance);
        var measured = new Dictionary<string, double>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == "Wallet")
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<int>((instrument, value, _, _) => measured[instrument.Name] = value);
        listener.SetMeasurementEventCallback<double>((instrument, value, _, _) => measured[instrument.Name] = value);
        listener.Start();

        listener.RecordObservableInstruments();
        Assert.Empty(measured.Where(pair => pair.Key.EndsWith(".count", StringComparison.Ordinal))); // nothing before the first count

        var statistics = await monitor.RefreshAsync(CancellationToken.None);
        listener.RecordObservableInstruments();

        Assert.Equal(new PendingSagaStatistics(2, 1, Now.AddMinutes(-6), 2, 1, Now.AddMinutes(-45)), statistics);
        Assert.Equal(2, measured[PendingSagaMonitor.TopUpsPendingName]);
        Assert.Equal(1, measured[PendingSagaMonitor.TopUpsStuckName]);
        Assert.Equal(360, measured[PendingSagaMonitor.TopUpsOldestAgeName]);
        Assert.Equal(300, measured[PendingSagaMonitor.TopUpsThresholdName]);
        Assert.Equal(2, measured[PendingSagaMonitor.WithdrawalsPendingName]);
        Assert.Equal(1, measured[PendingSagaMonitor.WithdrawalsStuckName]);
        Assert.Equal(2_700, measured[PendingSagaMonitor.WithdrawalsOldestAgeName]);
        Assert.Equal(1_800, measured[PendingSagaMonitor.WithdrawalsThresholdName]);

        // A count older than five intervals is not reported (the series go stale instead of repeating it).
        measured.Clear();
        clock.Now = Now.AddMinutes(3);
        listener.RecordObservableInstruments();
        Assert.False(measured.ContainsKey(PendingSagaMonitor.TopUpsStuckName));
        Assert.True(measured.ContainsKey(PendingSagaMonitor.TopUpsThresholdName));
    }

    [Fact]
    public async Task Without_pending_sagas_the_counts_are_zero()
    {
        await using var store = new TestWriteStore(new WalletIntegrationEventMapper());
        await using var scope = store.CreateScope();

        var statistics = await scope.ServiceProvider.GetRequiredService<IPendingSagaStatisticsReader>()
            .ReadAsync(Now, Now, CancellationToken.None);

        Assert.Equal(PendingSagaStatistics.None, statistics);
    }

    private static async Task<Guid> RequestTransferAsync(TestWriteStore store, Guid senderId, Guid recipientId, DateTime at)
    {
        await using var scope = store.CreateScope();
        var sender = await Wallets(scope).GetAsync(senderId, CancellationToken.None);
        var recipient = await Wallets(scope).GetAsync(recipientId, CancellationToken.None);
        var transfer = Transfer.Request(Guid.NewGuid(), sender!, recipient!, Money.Of(100), new FixedClock(at));
        Transfers(scope).Add(transfer);
        await UnitOfWork(scope).SaveChangesAsync();
        return transfer.Id;
    }

    private static async Task<Guid> OpenWalletAsync(TestWriteStore store, long balance = 0)
    {
        await using var scope = store.CreateScope();
        var customerId = Guid.NewGuid();
        scope.ServiceProvider.GetRequiredService<IVerifiedCustomerRepository>().Add(VerifiedCustomer.Record(customerId, Now));
        var wallet = WalletAccount.Open(Guid.NewGuid(), customerId, TimeProvider.System);
        if (balance > 0)
        {
            // Funded the public way: an approved card top-up (WalletAccount.TopUp is internal to the domain).
            var funding = TopUp.Request(Guid.NewGuid(), wallet, Money.Of(balance), TimeProvider.System);
            scope.ServiceProvider.GetRequiredService<ILedger>().Append(
                funding.Complete(wallet, Money.Of(balance), "seed", TimeProvider.System).Posting!);
        }

        Wallets(scope).Add(wallet);
        await UnitOfWork(scope).SaveChangesAsync();
        return wallet.Id;
    }

    private static async Task<Guid> OpenOwnedWalletAsync(TestWriteStore store, string ownerId, DateTime openedOn)
    {
        await using var scope = store.CreateScope();
        var customerId = Guid.NewGuid();
        scope.ServiceProvider.GetRequiredService<IVerifiedCustomerRepository>().Add(VerifiedCustomer.Record(customerId, Now, ownerId));
        var wallet = WalletAccount.Open(Guid.NewGuid(), customerId, new FixedClock(openedOn), ownerId);
        Wallets(scope).Add(wallet);
        await UnitOfWork(scope).SaveChangesAsync();
        return wallet.Id;
    }

    private static WalletDbContext Db(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<WalletDbContext>();

    private static IQueryable<OutboxMessage> Outbox(AsyncServiceScope scope) => Db(scope).Set<OutboxMessage>().AsNoTracking();

    private static IWalletRepository Wallets(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<IWalletRepository>();

    private static IWalletReadStore Reads(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<IWalletReadStore>();

    private static ITopUpRepository TopUps(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<ITopUpRepository>();

    private static ITransferRepository Transfers(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<ITransferRepository>();

    private static IUnitOfWork UnitOfWork(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

    private sealed class FixedClock(DateTime now) : TimeProvider
    {
        public DateTime Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => new(Now);
    }

    private sealed class TestMeterFactory : IMeterFactory
    {
        private readonly List<Meter> _meters = [];

        public Meter Create(MeterOptions options)
        {
            var meter = new Meter(options.Name, options.Version, options.Tags, scope: this);
            _meters.Add(meter);
            return meter;
        }

        public void Dispose() => _meters.ForEach(meter => meter.Dispose());
    }
}
