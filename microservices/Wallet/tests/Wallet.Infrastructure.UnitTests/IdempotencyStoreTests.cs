using Mehedi.Core.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Wallet.Application.Abstractions;
using Wallet.Application.Idempotency;
using Wallet.Application.IntegrationEvents;
using Wallet.Domain.Customers;
using Wallet.Domain.Ledger;
using Wallet.Domain.Transfers;
using Wallet.Domain.Wallets;
using Wallet.Infrastructure.Payments;
using Wallet.Infrastructure.Persistence;

namespace Wallet.Infrastructure.UnitTests;

/// <summary>
/// The <c>idempotency_keys</c> table (expiry, cleanup, in-flight records) and the database's last line against a double
/// posting, on SQLite (the same rules run on PostgreSQL in Wallet.Infrastructure.IntegrationTests).
/// </summary>
public class IdempotencyStoreTests
{
    private static readonly DateTime Now = new(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Only_expired_keys_are_deleted_batch_by_batch()
    {
        await using var store = new TestWriteStore(new WalletIntegrationEventMapper());
        await using (var scope = store.CreateScope())
        {
            var keys = Keys(scope);
            for (var i = 0; i < 5; i++)
            {
                keys.Add(IdempotencyRecord.Completed($"old-{i}", "h", null, 201, "{}", Now.AddDays(-2), TimeSpan.FromHours(24)));
            }

            keys.Add(IdempotencyRecord.Completed("fresh", "h", null, 201, "{}", Now.AddHours(-1), TimeSpan.FromHours(24)));
            await UnitOfWork(scope).SaveChangesAsync();
        }

        var cleanup = new IdempotencyKeyCleanupService(
            store.Services.GetRequiredService<IServiceScopeFactory>(),
            new FixedClock(Now),
            Options.Create(new IdempotencyOptions { Cleanup = { BatchSize = 2 } }),
            NullLogger<IdempotencyKeyCleanupService>.Instance);

        Assert.Equal(5, await cleanup.RunOnceAsync(CancellationToken.None));

        await using var check = store.CreateScope();
        var left = await check.ServiceProvider.GetRequiredService<WalletDbContext>().Set<IdempotencyRecord>().Select(r => r.Key).ToListAsync();
        Assert.Equal(["fresh"], left);
        Assert.Equal(0, await cleanup.RunOnceAsync(CancellationToken.None));
    }

    [Fact]
    public async Task An_expired_row_is_reused_by_a_new_request_with_the_same_key()
    {
        await using var store = new TestWriteStore(new WalletIntegrationEventMapper());
        await using (var scope = store.CreateScope())
        {
            Keys(scope).Add(IdempotencyRecord.Completed("k", "old", Guid.NewGuid(), 201, "{\"old\":true}", Now.AddDays(-2), TimeSpan.FromHours(24)));
            await UnitOfWork(scope).SaveChangesAsync();
        }

        var resourceId = Guid.NewGuid();
        await using (var scope = store.CreateScope())
        {
            var check = await IdempotencyKeys.CheckAsync<object>(Keys(scope), "k", "new", Now, CancellationToken.None);
            Assert.Null(check.Answer);
            check.Remember(Keys(scope), resourceId, 202, new { created = true }, Now, TimeSpan.FromHours(24));
            await UnitOfWork(scope).SaveChangesAsync();
        }

        await using var read = store.CreateScope();
        var saved = await Keys(read).FindAsync("k", CancellationToken.None);
        Assert.Equal("new", saved!.RequestHash);
        Assert.Equal(resourceId, saved.ResourceId);
        Assert.Equal(202, saved.StatusCode);
        Assert.Equal(Now.AddHours(24), saved.ExpiresOn);
    }

    [Fact]
    public async Task Two_requests_cannot_both_take_over_or_complete_one_in_flight_record()
    {
        await using var store = new TestWriteStore(new WalletIntegrationEventMapper());
        await using (var scope = store.CreateScope())
        {
            Keys(scope).Add(IdempotencyRecord.InFlight("k", "h", Guid.NewGuid(), Now.AddMinutes(-5), TimeSpan.FromHours(24), TimeSpan.FromSeconds(30)));
            await UnitOfWork(scope).SaveChangesAsync();
        }

        await using var first = store.CreateScope();
        await using var second = store.CreateScope();
        var a = await Keys(first).FindAsync("k", CancellationToken.None);
        var b = await Keys(second).FindAsync("k", CancellationToken.None);
        a!.TakeOver(Now, TimeSpan.FromSeconds(30));
        b!.TakeOver(Now, TimeSpan.FromSeconds(30));

        await UnitOfWork(first).SaveChangesAsync();
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() => UnitOfWork(second).SaveChangesAsync());
    }

    [Fact]
    public async Task Release_ends_the_lease_of_the_version_it_names_only()
    {
        await using var store = new TestWriteStore(new WalletIntegrationEventMapper());
        await using (var scope = store.CreateScope())
        {
            Keys(scope).Add(IdempotencyRecord.InFlight("k", "h", Guid.NewGuid(), Now, TimeSpan.FromHours(24), TimeSpan.FromSeconds(30)));
            await UnitOfWork(scope).SaveChangesAsync();
        }

        await using (var scope = store.CreateScope())
        {
            await Keys(scope).ReleaseAsync("k", version: 7, Now, CancellationToken.None); // someone else's version: no-op
            Assert.True((await Keys(scope).FindAsync("k", CancellationToken.None))!.IsLocked(Now));
        }

        await using (var scope = store.CreateScope())
        {
            await Keys(scope).ReleaseAsync("k", version: 0, Now, CancellationToken.None);
        }

        await using var read = store.CreateScope();
        var record = await Keys(read).FindAsync("k", CancellationToken.None);
        Assert.False(record!.IsLocked(Now));
        Assert.Equal(1, record.Version);
    }

    [Fact]
    public async Task The_database_refuses_a_second_posting_of_the_same_transfer_to_a_wallet()
    {
        await using var store = new TestWriteStore(new WalletIntegrationEventMapper());
        var (sender, recipient) = (await OpenWalletAsync(store), await OpenWalletAsync(store));
        var transferId = Guid.NewGuid();

        await using (var scope = store.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ILedger>().Append(Posting.Transfer(transferId, sender, recipient, Money.Of(100), Now));
            await UnitOfWork(scope).SaveChangesAsync();
        }

        await using var again = store.CreateScope();
        again.ServiceProvider.GetRequiredService<ILedger>().Append(Posting.Transfer(transferId, sender, recipient, Money.Of(100), Now));
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() => UnitOfWork(again).SaveChangesAsync());
    }

    [Fact]
    public async Task Two_screening_results_for_one_transfer_at_the_same_moment_post_it_once()
    {
        await using var store = new TestWriteStore(new WalletIntegrationEventMapper());
        var (senderId, recipientId) = (await OpenWalletAsync(store, balance: 10_000), await OpenWalletAsync(store));
        Guid transferId;
        await using (var scope = store.CreateScope())
        {
            var sender = await Wallets(scope).GetAsync(senderId, CancellationToken.None);
            var recipient = await Wallets(scope).GetAsync(recipientId, CancellationToken.None);
            var transfer = Transfer.Request(Guid.NewGuid(), sender!, recipient!, Money.Of(2_500), TimeProvider.System);
            scope.ServiceProvider.GetRequiredService<ITransferRepository>().Add(transfer);
            await UnitOfWork(scope).SaveChangesAsync();
            transferId = transfer.Id;
        }

        // Cleared delivered twice (two event ids, so the inbox lets both in), handled by two consumers at once.
        await using var first = store.CreateScope();
        await using var second = store.CreateScope();
        await CompleteAsync(first, transferId);
        await CompleteAsync(second, transferId);

        await UnitOfWork(first).SaveChangesAsync();
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() => UnitOfWork(second).SaveChangesAsync());

        await using var read = store.CreateScope();
        var db = read.ServiceProvider.GetRequiredService<WalletDbContext>();
        Assert.Equal(2, await db.Set<LedgerEntry>().CountAsync(entry => entry.PostingId == transferId));
        var senderAfter = await Wallets(read).GetAsync(senderId, CancellationToken.None);
        var recipientAfter = await Wallets(read).GetAsync(recipientId, CancellationToken.None);
        Assert.Equal(7_500, senderAfter!.Balance.MinorUnits);
        Assert.Equal(2_500, recipientAfter!.Balance.MinorUnits);
    }

    [Fact]
    public void The_record_version_is_the_concurrency_token_and_the_ledger_posting_is_unique_per_wallet()
    {
        using var context = new WalletDbContext(
            new DbContextOptionsBuilder<WalletDbContext>().UseNpgsql("Host=unused;Database=unused;").Options);
        var model = context.GetService<IDesignTimeModel>().Model;
        var keys = model.FindEntityType(typeof(IdempotencyRecord))!;
        var ledger = model.FindEntityType(typeof(LedgerEntry))!;

        Assert.True(keys.FindProperty(nameof(IdempotencyRecord.Version))!.IsConcurrencyToken);
        Assert.Contains(keys.GetIndexes(), index => index.Properties.Single().Name == nameof(IdempotencyRecord.ExpiresOn));
        Assert.Contains(ledger.GetIndexes(), index => index.IsUnique
            && index.Properties.Select(p => p.Name).SequenceEqual([nameof(LedgerEntry.PostingId), nameof(LedgerEntry.WalletId)]));
    }

    [Fact]
    public async Task The_fake_card_gateway_charges_a_top_up_once_and_refuses_another_amount_for_it()
    {
        var gateway = new FakeCardGateway();
        var topUpId = Guid.NewGuid();

        var first = await gateway.ChargeAsync(topUpId, 5_000, "BDT", CancellationToken.None);
        var again = await gateway.ChargeAsync(topUpId, 5_000, "BDT", CancellationToken.None);
        var other = await gateway.ChargeAsync(topUpId, 6_000, "BDT", CancellationToken.None);

        Assert.True(first.Approved);
        Assert.Equal(first, again);
        Assert.False(other.Approved);
        Assert.Equal(FakeCardGateway.IdempotencyMismatch, other.DeclineReason);
        Assert.Equal(1, gateway.ChargeCount);
    }

    private static async Task CompleteAsync(AsyncServiceScope scope, Guid transferId)
    {
        var transfer = await scope.ServiceProvider.GetRequiredService<ITransferRepository>().GetAsync(transferId, CancellationToken.None);
        var sender = await Wallets(scope).GetAsync(transfer!.FromWalletId, CancellationToken.None);
        var recipient = await Wallets(scope).GetAsync(transfer.ToWalletId, CancellationToken.None);
        Assert.False(transfer.IsFinished);
        scope.ServiceProvider.GetRequiredService<ILedger>().Append(transfer.Complete(sender!, recipient!, TimeProvider.System));
    }

    private static async Task<Guid> OpenWalletAsync(TestWriteStore store, long balance = 0)
    {
        await using var scope = store.CreateScope();
        var customerId = Guid.NewGuid();
        scope.ServiceProvider.GetRequiredService<IVerifiedCustomerRepository>().Add(VerifiedCustomer.Record(customerId, Now));
        var wallet = WalletAccount.Open(Guid.NewGuid(), customerId, TimeProvider.System);
        if (balance > 0)
        {
            scope.ServiceProvider.GetRequiredService<ILedger>().Append(wallet.TopUp(Guid.NewGuid(), Money.Of(balance), TimeProvider.System));
        }

        Wallets(scope).Add(wallet);
        await UnitOfWork(scope).SaveChangesAsync();
        return wallet.Id;
    }

    private static IIdempotencyStore Keys(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<IIdempotencyStore>();

    private static IWalletRepository Wallets(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<IWalletRepository>();

    private static IUnitOfWork UnitOfWork(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

    private sealed class FixedClock(DateTime now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(now);
    }
}
