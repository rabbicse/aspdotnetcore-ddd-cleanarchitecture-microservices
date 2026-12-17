using Microsoft.EntityFrameworkCore;
using Wallet.Application.Abstractions;
using Wallet.Domain.Customers;
using Wallet.Domain.Ledger;
using Wallet.Domain.Transfers;
using Wallet.Domain.Wallets;
using Wallet.Domain.Withdrawals;

namespace Wallet.Infrastructure.Persistence;

// The ports of the domain and the application on WalletDbContext. Adds are staged; IUnitOfWork.SaveChangesAsync
// commits them together (one transaction), with the outbox rows of the domain events they raised.

/// <summary>Wallets, loaded with their open holds (closed ones never change again and do not count).</summary>
internal sealed class WalletRepository(WalletDbContext dbContext) : IWalletRepository
{
    private IQueryable<WalletAccount> Wallets =>
        dbContext.Set<WalletAccount>().Include(wallet => wallet.Holds.Where(hold => hold.Status == HoldStatus.Open));

    public Task<WalletAccount?> GetAsync(Guid walletId, CancellationToken cancellationToken) =>
        Wallets.SingleOrDefaultAsync(wallet => wallet.Id == walletId, cancellationToken);

    public Task<WalletAccount?> GetByCustomerIdAsync(Guid customerId, CancellationToken cancellationToken) =>
        Wallets.SingleOrDefaultAsync(wallet => wallet.CustomerId == customerId, cancellationToken);

    public Task<WalletAccount?> GetByOwnerAsync(string ownerId, CancellationToken cancellationToken) =>
        Wallets.Where(wallet => wallet.OwnerId == ownerId)
            .OrderBy(wallet => wallet.OpenedOn)
            .ThenBy(wallet => wallet.Id)
            .FirstOrDefaultAsync(cancellationToken);

    public void Add(WalletAccount wallet) => dbContext.Add(wallet);
}

internal sealed class VerifiedCustomerRepository(WalletDbContext dbContext) : IVerifiedCustomerRepository
{
    public async Task<VerifiedCustomer?> FindAsync(Guid customerId, CancellationToken cancellationToken) =>
        await dbContext.Set<VerifiedCustomer>().FindAsync([customerId], cancellationToken).ConfigureAwait(false);

    public void Add(VerifiedCustomer customer) => dbContext.Add(customer);
}

internal sealed class TransferRepository(WalletDbContext dbContext) : ITransferRepository
{
    public async Task<Transfer?> GetAsync(Guid transferId, CancellationToken cancellationToken) =>
        await dbContext.Set<Transfer>().FindAsync([transferId], cancellationToken).ConfigureAwait(false);

    public void Add(Transfer transfer) => dbContext.Add(transfer);
}

internal sealed class WithdrawalRepository(WalletDbContext dbContext) : IWithdrawalRepository
{
    public async Task<Withdrawal?> GetAsync(Guid withdrawalId, CancellationToken cancellationToken) =>
        await dbContext.Set<Withdrawal>().FindAsync([withdrawalId], cancellationToken).ConfigureAwait(false);

    public void Add(Withdrawal withdrawal) => dbContext.Add(withdrawal);
}

/// <summary>The append-only ledger: entries are only ever added.</summary>
internal sealed class EfLedger(WalletDbContext dbContext) : ILedger
{
    public void Append(Posting posting)
    {
        ArgumentNullException.ThrowIfNull(posting);
        dbContext.AddRange(posting.Entries);
    }

    public async Task<IReadOnlyList<LedgerEntry>> GetEntriesAsync(Guid walletId, int limit, CancellationToken cancellationToken) =>
        await dbContext.Set<LedgerEntry>()
            .AsNoTracking()
            .Where(entry => entry.WalletId == walletId)
            .OrderByDescending(entry => entry.CreatedOn)
            .ThenBy(entry => entry.PostingId)
            .Take(limit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
}

/// <summary>The <c>idempotency_keys</c> table.</summary>
internal sealed class EfIdempotencyStore(WalletDbContext dbContext) : IIdempotencyStore
{
    private DbSet<IdempotencyRecord> Records => dbContext.Set<IdempotencyRecord>();

    public Task<IdempotencyRecord?> FindAsync(string key, CancellationToken cancellationToken) =>
        Records.SingleOrDefaultAsync(record => record.Key == key, cancellationToken);

    public void Add(IdempotencyRecord record) => dbContext.Add(record);

    public void Remove(IdempotencyRecord record) => dbContext.Remove(record);

    public Task ReleaseAsync(string key, int version, DateTime now, CancellationToken cancellationToken) =>
        Records
            .Where(record => record.Key == key && record.Version == version && record.StatusCode == null)
            .ExecuteUpdateAsync(
                set => set.SetProperty(record => record.LockedUntil, now).SetProperty(record => record.Version, record => record.Version + 1),
                cancellationToken);

    public Task<int> DeleteExpiredAsync(DateTime now, int batchSize, CancellationToken cancellationToken) =>
        Records
            .Where(record => Records
                .Where(expired => expired.ExpiresOn <= now)
                .OrderBy(expired => expired.ExpiresOn)
                .Take(batchSize)
                .Select(expired => expired.Key)
                .Contains(record.Key))
            .ExecuteDeleteAsync(cancellationToken);
}
