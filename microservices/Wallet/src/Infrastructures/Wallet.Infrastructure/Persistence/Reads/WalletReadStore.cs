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
/// <remarks>
/// With a standby, a single-row read that finds nothing there is asked again on the primary
/// (<see cref="StandbyMissFallback"/>), and the request reads the primary from then on; lists are not.
/// </remarks>
internal sealed class WalletReadStore(Func<DbContext> pickContext, StandbyMissFallback? missFallback = null) : IWalletReadStore
{
    private DbContext? _context;

    /// <summary>The context this request reads (picked once; the primary's after a miss on the standby).</summary>
    internal DbContext Context => _context ??= pickContext();

    /// <summary>Whether a single-row read the standby does not have is asked again on the primary.</summary>
    internal bool AsksThePrimaryOnAMiss => missFallback is not null;

    private static IQueryable<WalletAccount> Wallets(DbContext context) => context.WalletsWithOpenHolds().AsNoTracking();

    public Task<WalletAccount?> GetWalletAsync(Guid walletId, CancellationToken cancellationToken) =>
        FindAsync("wallet", context => Wallets(context).SingleOrDefaultAsync(wallet => wallet.Id == walletId, cancellationToken));

    public Task<WalletAccount?> GetWalletByCustomerAsync(Guid customerId, CancellationToken cancellationToken) =>
        FindAsync("wallet", context =>
            Wallets(context).SingleOrDefaultAsync(wallet => wallet.CustomerId == customerId, cancellationToken));

    // A closed wallet (the customer was deleted) is never "mine" again: after a re-registration the new one is.
    public Task<WalletAccount?> GetWalletByOwnerAsync(string ownerId, CancellationToken cancellationToken) =>
        FindAsync("wallet", context => Wallets(context)
            .Where(wallet => wallet.OwnerId == ownerId && wallet.Status != WalletStatus.Closed)
            .OrderBy(wallet => wallet.Status == WalletStatus.Active ? 0 : 1)
            .ThenBy(wallet => wallet.OpenedOn)
            .ThenBy(wallet => wallet.Id)
            .FirstOrDefaultAsync(cancellationToken));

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
        FindAsync("transfer", context =>
            context.Set<Transfer>().AsNoTracking().SingleOrDefaultAsync(transfer => transfer.Id == transferId, cancellationToken));

    // Index IX_transfers_from_wallet_id_created_on.
    public async Task<IReadOnlyList<Transfer>> GetSentTransfersAsync(Guid walletId, int count, CancellationToken cancellationToken) =>
        await Context.Set<Transfer>()
            .AsNoTracking()
            .Where(transfer => transfer.FromWalletId == walletId)
            .OrderByDescending(transfer => transfer.CreatedOn)
            .ThenByDescending(transfer => transfer.Id)
            .Take(count)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

    // Index IX_transfer_receipts_recipient_wallet_id_decided_on. The receipt is the recipient's side of the transfer, on
    // the recipient's shard (the transfer itself is on the sender's, which may be another database).
    public async Task<IReadOnlyList<TransferReceipt>> GetReceivedTransfersAsync(Guid walletId, int count, CancellationToken cancellationToken) =>
        await Context.Set<TransferReceipt>()
            .AsNoTracking()
            .Where(receipt => receipt.RecipientWalletId == walletId)
            .OrderByDescending(receipt => receipt.DecidedOn)
            .ThenByDescending(receipt => receipt.Id)
            .Take(count)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

    public Task<TopUp?> GetTopUpAsync(Guid topUpId, CancellationToken cancellationToken) =>
        FindAsync("top-up", context =>
            context.Set<TopUp>().AsNoTracking().SingleOrDefaultAsync(topUp => topUp.Id == topUpId, cancellationToken));

    public Task<Withdrawal?> GetWithdrawalAsync(Guid withdrawalId, CancellationToken cancellationToken) =>
        FindAsync("withdrawal", context => context.Set<Withdrawal>().AsNoTracking()
            .SingleOrDefaultAsync(withdrawal => withdrawal.Id == withdrawalId, cancellationToken));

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

    /// <summary>
    /// One row by <paramref name="query"/>; when the standby has none, the primary's answer (and the request reads the
    /// primary from then on).
    /// </summary>
    private async Task<T?> FindAsync<T>(string what, Func<DbContext, Task<T?>> query)
        where T : class
    {
        var found = await query(Context).ConfigureAwait(false);
        if (found is not null || missFallback is null)
        {
            return found;
        }

        var primary = missFallback.SwitchToPrimary();
        if (primary is null)
        {
            return null; // this request already read the primary
        }

        _context = primary;
        found = await query(primary).ConfigureAwait(false);
        missFallback.Reread(what, found is not null);
        return found;
    }
}
