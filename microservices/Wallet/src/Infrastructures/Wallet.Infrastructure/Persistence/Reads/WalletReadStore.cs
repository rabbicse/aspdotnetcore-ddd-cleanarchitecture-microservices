using Microsoft.EntityFrameworkCore;
using Wallet.Application.Abstractions;
using Wallet.Domain.Ledger;
using Wallet.Domain.TopUps;
using Wallet.Domain.Transfers;
using Wallet.Domain.Wallets;
using Wallet.Domain.Withdrawals;

namespace Wallet.Infrastructure.Persistence.Reads;

/// <summary>
/// <see cref="IWalletReadStore"/> on EF Core: untracked reads of the write model's tables. The context is picked at
/// the first query (so after <see cref="ReadAfterWriteRouter"/> has run): the read-only context on the standby, or the
/// write context on the primary (no read connection configured, or this request's wait for the standby timed out).
/// Every query is <c>AsNoTracking</c> either way, and nothing here saves.
/// </summary>
internal sealed class WalletReadStore(Func<DbContext> pickContext) : IWalletReadStore
{
    private DbContext? _context;

    /// <summary>The context this request reads (picked once).</summary>
    internal DbContext Context => _context ??= pickContext();

    private IQueryable<WalletAccount> Wallets => Context.WalletsWithOpenHolds().AsNoTracking();

    public Task<WalletAccount?> GetWalletAsync(Guid walletId, CancellationToken cancellationToken) =>
        Wallets.SingleOrDefaultAsync(wallet => wallet.Id == walletId, cancellationToken);

    public Task<WalletAccount?> GetWalletByCustomerAsync(Guid customerId, CancellationToken cancellationToken) =>
        Wallets.SingleOrDefaultAsync(wallet => wallet.CustomerId == customerId, cancellationToken);

    // A closed wallet (the customer was deleted) is never "mine" again: after a re-registration the new one is.
    public Task<WalletAccount?> GetWalletByOwnerAsync(string ownerId, CancellationToken cancellationToken) =>
        Wallets.Where(wallet => wallet.OwnerId == ownerId && wallet.Status != WalletStatus.Closed)
            .OrderBy(wallet => wallet.Status == WalletStatus.Active ? 0 : 1)
            .ThenBy(wallet => wallet.OpenedOn)
            .ThenBy(wallet => wallet.Id)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<LedgerEntry>> GetLedgerAsync(Guid walletId, int limit, CancellationToken cancellationToken) =>
        await Context.Set<LedgerEntry>()
            .AsNoTracking()
            .Where(entry => entry.WalletId == walletId)
            .OrderByDescending(entry => entry.CreatedOn)
            .ThenBy(entry => entry.PostingId)
            .Take(limit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

    public Task<Transfer?> GetTransferAsync(Guid transferId, CancellationToken cancellationToken) =>
        Context.Set<Transfer>().AsNoTracking().SingleOrDefaultAsync(transfer => transfer.Id == transferId, cancellationToken);

    // Indexes IX_transfers_from_wallet_id_created_on and IX_transfers_to_wallet_id_created_on (one per direction).
    public async Task<IReadOnlyList<Transfer>> GetTransfersAsync(
        Guid walletId, int offset, int limit, CancellationToken cancellationToken) =>
        await Context.Set<Transfer>()
            .AsNoTracking()
            .Where(transfer => transfer.FromWalletId == walletId || transfer.ToWalletId == walletId)
            .OrderByDescending(transfer => transfer.CreatedOn)
            .ThenByDescending(transfer => transfer.Id)
            .Skip(offset)
            .Take(limit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

    public Task<TopUp?> GetTopUpAsync(Guid topUpId, CancellationToken cancellationToken) =>
        Context.Set<TopUp>().AsNoTracking().SingleOrDefaultAsync(topUp => topUp.Id == topUpId, cancellationToken);

    public Task<Withdrawal?> GetWithdrawalAsync(Guid withdrawalId, CancellationToken cancellationToken) =>
        Context.Set<Withdrawal>().AsNoTracking()
            .SingleOrDefaultAsync(withdrawal => withdrawal.Id == withdrawalId, cancellationToken);

    // Index IX_withdrawals_wallet_id_created_on.
    public async Task<IReadOnlyList<Withdrawal>> GetWithdrawalsAsync(
        Guid walletId, int offset, int limit, CancellationToken cancellationToken) =>
        await Context.Set<Withdrawal>()
            .AsNoTracking()
            .Where(withdrawal => withdrawal.WalletId == walletId)
            .OrderByDescending(withdrawal => withdrawal.CreatedOn)
            .ThenByDescending(withdrawal => withdrawal.Id)
            .Skip(offset)
            .Take(limit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
}
