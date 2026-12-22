using Mehedi.Core.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Wallet.Application.Abstractions;
using Wallet.Application.IntegrationEvents;
using Wallet.Application.Sharding;
using Wallet.Domain.Customers;
using Wallet.Domain.TopUps;
using Wallet.Domain.Transfers;
using Wallet.Domain.Wallets;
using Wallet.Domain.Withdrawals;
using Wallet.Infrastructure.Persistence;

namespace Wallet.Infrastructure.UnitTests;

/// <summary>
/// The unit of work turns lost races into <see cref="ConcurrencyConflictException"/> (SQLite here; the same tests run
/// on PostgreSQL in Wallet.Infrastructure.IntegrationTests).
/// </summary>
public class ConcurrencyTests
{
    [Fact]
    public async Task A_stale_wallet_version_is_a_concurrency_conflict()
    {
        await using var store = new TestWriteStore(new WalletIntegrationEventMapper());
        var walletId = await OpenWalletAsync(store);

        await using var first = store.CreateScope();
        await using var second = store.CreateScope();
        var a = await Wallets(first).GetAsync(walletId, CancellationToken.None);
        var b = await Wallets(second).GetAsync(walletId, CancellationToken.None);
        a!.Suspend(WalletAccount.KycPendingReason, TimeProvider.System);
        b!.Close(TimeProvider.System);

        await UnitOfWork(first).SaveChangesAsync();
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() => UnitOfWork(second).SaveChangesAsync());

        await using var check = store.CreateScope();
        var saved = await Wallets(check).GetAsync(walletId, CancellationToken.None);
        Assert.Equal(WalletStatus.Suspended, saved!.Status);
        Assert.Equal(WalletAccount.KycPendingReason, saved.StatusReason);
        Assert.Equal(1, saved.Version);
    }

    [Fact]
    public async Task A_wallet_a_request_relied_on_conflicts_if_it_changed_but_readers_do_not_conflict_with_each_other()
    {
        await using var store = new TestWriteStore(new WalletIntegrationEventMapper());
        var walletId = await OpenWalletAsync(store);

        await using var reader1 = store.CreateScope();
        await using var reader2 = store.CreateScope();
        await using var closer = store.CreateScope();
        var r1 = await Wallets(reader1).GetAsync(walletId, CancellationToken.None);
        var r2 = await Wallets(reader2).GetAsync(walletId, CancellationToken.None);
        var c = await Wallets(closer).GetAsync(walletId, CancellationToken.None);

        // Two requests that only read the wallet's status both commit, and the version stays.
        Wallets(reader1).ConfirmUnchanged(r1!);
        await UnitOfWork(reader1).SaveChangesAsync();
        c!.Close(TimeProvider.System);
        await UnitOfWork(closer).SaveChangesAsync();

        // A request that read it before the closure committed fails instead of relying on a stale status.
        Wallets(reader2).ConfirmUnchanged(r2!);
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() => UnitOfWork(reader2).SaveChangesAsync());

        await using var check = store.CreateScope();
        var saved = await Wallets(check).GetAsync(walletId, CancellationToken.None);
        Assert.Equal(WalletStatus.Closed, saved!.Status);
        Assert.Equal(1, saved.Version);
    }

    [Fact]
    public async Task A_duplicate_idempotency_key_is_a_concurrency_conflict()
    {
        await using var store = new TestWriteStore(new WalletIntegrationEventMapper());
        await using var first = store.CreateScope();
        await using var second = store.CreateScope();
        first.ServiceProvider.GetRequiredService<IIdempotencyStore>().Add(IdempotencyRecord.Completed("k", "a", ShardedId.New(VirtualShard.Restore(0), TimeProvider.System), 201, "{}", DateTime.UtcNow, TimeSpan.FromHours(24)));
        second.ServiceProvider.GetRequiredService<IIdempotencyStore>().Add(IdempotencyRecord.Completed("k", "b", ShardedId.New(VirtualShard.Restore(0), TimeProvider.System), 201, "{}", DateTime.UtcNow, TimeSpan.FromHours(24)));

        await UnitOfWork(first).SaveChangesAsync();

        await Assert.ThrowsAsync<ConcurrencyConflictException>(() => UnitOfWork(second).SaveChangesAsync());
    }

    [Fact]
    public void The_wallet_version_is_the_concurrency_token_and_customer_id_is_unique()
    {
        using var context = new WalletDbContext(
            new DbContextOptionsBuilder<WalletDbContext>().UseNpgsql("Host=unused;Database=unused;").Options);
        var wallets = context.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(WalletAccount))!;

        Assert.Equal("wallets", wallets.GetTableName());
        Assert.True(wallets.FindProperty(nameof(WalletAccount.Version))!.IsConcurrencyToken);
        Assert.Contains(wallets.GetIndexes(), index =>
            index.IsUnique && index.Properties.Single().Name == nameof(WalletAccount.CustomerId));
    }

    [Theory]
    [InlineData(typeof(VerifiedCustomer), "verified_customers")]
    [InlineData(typeof(TopUp), "top_ups")]
    [InlineData(typeof(Transfer), "transfers")]
    [InlineData(typeof(Withdrawal), "withdrawals")]
    public void Every_aggregate_has_its_version_as_the_concurrency_token(Type aggregate, string table)
    {
        using var context = new WalletDbContext(
            new DbContextOptionsBuilder<WalletDbContext>().UseNpgsql("Host=unused;Database=unused;").Options);
        var entity = context.GetService<IDesignTimeModel>().Model.FindEntityType(aggregate)!;

        Assert.Equal(table, entity.GetTableName());
        var version = entity.FindProperty("Version")!;
        Assert.True(version.IsConcurrencyToken);
        Assert.Equal("version", version.GetColumnName());
    }

    [Fact]
    public void The_wallet_status_is_stored_as_text()
    {
        using var context = new WalletDbContext(
            new DbContextOptionsBuilder<WalletDbContext>().UseNpgsql("Host=unused;Database=unused;").Options);
        var wallets = context.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(WalletAccount))!;

        var status = wallets.FindProperty(nameof(WalletAccount.Status))!;
        Assert.Equal("status", status.GetColumnName());
        Assert.Equal(typeof(string), status.GetProviderClrType());
        Assert.Null(wallets.FindProperty(nameof(WalletAccount.IsActive)));
    }

    private static async Task<Guid> OpenWalletAsync(TestWriteStore store)
    {
        await using var scope = store.CreateScope();
        var customerId = Guid.NewGuid();
        scope.ServiceProvider.GetRequiredService<IVerifiedCustomerRepository>().Add(VerifiedCustomer.Record(customerId, DateTime.UtcNow));
        var wallet = WalletAccount.Open(Guid.NewGuid(), customerId, TimeProvider.System);
        Wallets(scope).Add(wallet);
        await UnitOfWork(scope).SaveChangesAsync();
        return wallet.Id;
    }

    private static IWalletRepository Wallets(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<IWalletRepository>();

    private static IUnitOfWork UnitOfWork(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
}
