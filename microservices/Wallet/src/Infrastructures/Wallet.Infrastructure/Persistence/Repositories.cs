using Microsoft.EntityFrameworkCore;
using Wallet.Application.Abstractions;
using Wallet.Domain.Customers;
using Wallet.Domain.Ledger;
using Wallet.Domain.TopUps;
using Wallet.Domain.Transfers;
using Wallet.Domain.Wallets;
using Wallet.Domain.Withdrawals;

namespace Wallet.Infrastructure.Persistence;

// The ports of the domain and the application on WalletDbContext. Adds are staged; IUnitOfWork.SaveChangesAsync
// commits them together (one transaction), with the outbox rows of the domain events they raised. What the queries
// read (lists, the owner's wallet) is the read side's: Reads/WalletReadStore.cs.

/// <summary>Wallets, loaded with their open holds (closed ones never change again and do not count).</summary>
internal sealed class WalletRepository(WalletDbContext dbContext) : IWalletRepository
{
    private IQueryable<WalletAccount> Wallets => dbContext.WalletsWithOpenHolds();

    public Task<WalletAccount?> GetAsync(Guid walletId, CancellationToken cancellationToken) =>
        Wallets.SingleOrDefaultAsync(wallet => wallet.Id == walletId, cancellationToken);

    public Task<WalletAccount?> GetByCustomerIdAsync(Guid customerId, CancellationToken cancellationToken) =>
        Wallets.SingleOrDefaultAsync(wallet => wallet.CustomerId == customerId, cancellationToken);

    public void Add(WalletAccount wallet) => dbContext.Add(wallet);

    // Marking the token modified (same value) makes EF write `version = v WHERE version = v`: the save fails if a
    // lifecycle change bumped it meanwhile, and two requests that only read the wallet both pass.
    public void ConfirmUnchanged(WalletAccount wallet) =>
        dbContext.Entry(wallet).Property(nameof(WalletAccount.Version)).IsModified = true;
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

    // Index IX_transfers_status_created_on: only the (few) transfers still in Screening are scanned.
    public async Task<IReadOnlyList<Guid>> FindWaitingSinceAsync(DateTime cutoff, int limit, CancellationToken cancellationToken) =>
        await dbContext.Set<Transfer>()
            .AsNoTracking()
            .Where(transfer => transfer.Status == TransferStatus.Screening && transfer.CreatedOn <= cutoff)
            .OrderBy(transfer => transfer.CreatedOn)
            .Select(transfer => transfer.Id)
            .Take(limit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

    // Index IX_transfers_status_created_on: only the (few) settling transfers are scanned. The aggregate checks again
    // (Transfer.RequestCreditAgain); this only picks the candidates.
    public async Task<IReadOnlyList<Guid>> FindCreditRequestsDueAsync(
        DateTime cutoff, int maxResends, int limit, CancellationToken cancellationToken) =>
        await dbContext.Set<Transfer>()
            .AsNoTracking()
            .Where(transfer => transfer.Status == TransferStatus.Settling
                               && transfer.CreditResends < maxResends
                               && (transfer.CreditRequestedOn ?? transfer.UpdatedOn) <= cutoff)
            .OrderBy(transfer => transfer.CreditRequestedOn ?? transfer.UpdatedOn)
            .Select(transfer => transfer.Id)
            .Take(limit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

    public void Add(Transfer transfer) => dbContext.Add(transfer);
}

internal sealed class TransferReceiptRepository(WalletDbContext dbContext) : ITransferReceiptRepository
{
    public async Task<TransferReceipt?> GetAsync(Guid transferId, CancellationToken cancellationToken) =>
        await dbContext.Set<TransferReceipt>().FindAsync([transferId], cancellationToken).ConfigureAwait(false);

    public void Add(TransferReceipt receipt) => dbContext.Add(receipt);
}

internal sealed class TopUpRepository(WalletDbContext dbContext) : ITopUpRepository
{
    public async Task<TopUp?> GetAsync(Guid topUpId, CancellationToken cancellationToken) =>
        await dbContext.Set<TopUp>().FindAsync([topUpId], cancellationToken).ConfigureAwait(false);

    // Index IX_top_ups_status_created_on: only the (few) pending top-ups are scanned. The aggregate checks again
    // (TopUp.RequestChargeAgain); this only picks the candidates, and skips those already asked for too often.
    public async Task<IReadOnlyList<Guid>> FindChargeRequestsDueAsync(
        DateTime cutoff, int maxResends, int limit, CancellationToken cancellationToken) =>
        await dbContext.Set<TopUp>()
            .AsNoTracking()
            .Where(topUp => topUp.Status == TopUpStatus.Pending
                            && topUp.ChargeResends < maxResends
                            && (topUp.ChargeResentOn ?? topUp.CreatedOn) <= cutoff)
            .OrderBy(topUp => topUp.ChargeResentOn ?? topUp.CreatedOn)
            .Select(topUp => topUp.Id)
            .Take(limit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

    public void Add(TopUp topUp) => dbContext.Add(topUp);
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
}

/// <summary>The <c>idempotency_keys</c> table.</summary>
internal sealed class EfIdempotencyStore(WalletDbContext dbContext) : IIdempotencyStore
{
    private DbSet<IdempotencyRecord> Records => dbContext.Set<IdempotencyRecord>();

    public Task<IdempotencyRecord?> FindAsync(string key, CancellationToken cancellationToken) =>
        Records.SingleOrDefaultAsync(record => record.Key == key, cancellationToken);

    public void Add(IdempotencyRecord record) => dbContext.Add(record);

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
