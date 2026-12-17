using Mehedi.Core.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Wallet.Application.Abstractions;
using Wallet.Application.IntegrationEvents;
using Wallet.Domain.Customers;
using Wallet.Domain.Wallets;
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
        a!.Credit(Money.Of(100));
        b!.Credit(Money.Of(200));

        await UnitOfWork(first).SaveChangesAsync();
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() => UnitOfWork(second).SaveChangesAsync());

        await using var check = store.CreateScope();
        var saved = await Wallets(check).GetAsync(walletId, CancellationToken.None);
        Assert.Equal(Money.Of(100), saved!.Balance);
        Assert.Equal(1, saved.Version);
    }

    [Fact]
    public async Task A_duplicate_idempotency_key_is_a_concurrency_conflict()
    {
        await using var store = new TestWriteStore(new WalletIntegrationEventMapper());
        await using var first = store.CreateScope();
        await using var second = store.CreateScope();
        first.ServiceProvider.GetRequiredService<IIdempotencyStore>().Add(IdempotencyRecord.Completed("k", "a", null, 201, "{}", DateTime.UtcNow, TimeSpan.FromHours(24)));
        second.ServiceProvider.GetRequiredService<IIdempotencyStore>().Add(IdempotencyRecord.Completed("k", "b", null, 201, "{}", DateTime.UtcNow, TimeSpan.FromHours(24)));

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
