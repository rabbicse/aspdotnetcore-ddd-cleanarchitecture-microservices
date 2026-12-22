using Microsoft.EntityFrameworkCore;
using Wallet.Application.Sagas;
using Wallet.Domain.Ledger;
using Wallet.Domain.Transfers;

namespace Wallet.Infrastructure.Persistence;

/// <summary>
/// The scope's shard's clearing account against the transfers and receipts that explain it
/// (<see cref="ClearingStatistics"/>): three aggregate statements, each on a partial index of only the rows that went
/// through the clearing accounts (<c>IX_ledger_entries_clearing</c>, <c>IX_transfers_via_clearing</c>,
/// <c>IX_transfer_receipts_via_clearing</c>). Plain reads, no locks. The statements are not one snapshot: a leg that
/// commits between them shows as a one-interval mismatch, which is why the alert waits several intervals.
/// </summary>
internal sealed class ClearingReconciliationReader(WalletDbContext dbContext) : IClearingReconciliationReader
{
    public async Task<ClearingStatistics> ReadAsync(DateTime stuckCutoff, CancellationToken cancellationToken)
    {
        var balance = await dbContext.Set<LedgerEntry>().AsNoTracking()
            .Where(entry => entry.Account == LedgerAccount.Clearing)
            .SumAsync(entry => (long?)entry.AmountMinor, cancellationToken)
            .ConfigureAwait(false) ?? 0;

        var sent = await dbContext.Set<Transfer>().AsNoTracking()
            .Where(transfer => transfer.ViaClearing
                               && (transfer.Status == TransferStatus.Settling || transfer.Status == TransferStatus.Completed))
            .GroupBy(_ => 1)
            .Select(transfers => new Sent(
                transfers.Where(transfer => transfer.Status == TransferStatus.Settling).Sum(transfer => (long?)transfer.Amount.MinorUnits) ?? 0,
                transfers.Where(transfer => transfer.Status == TransferStatus.Completed).Sum(transfer => (long?)transfer.Amount.MinorUnits) ?? 0,
                transfers.Count(transfer => transfer.Status == TransferStatus.Settling),
                transfers.Count(transfer => transfer.Status == TransferStatus.Settling && transfer.UpdatedOn <= stuckCutoff),
                transfers.Where(transfer => transfer.Status == TransferStatus.Settling).Min(transfer => (DateTime?)transfer.UpdatedOn)))
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false) ?? Sent.None;

        var received = await dbContext.Set<TransferReceipt>().AsNoTracking()
            .Where(receipt => receipt.ViaClearing && receipt.Status == TransferReceiptStatus.Credited)
            .SumAsync(receipt => (long?)receipt.Amount.MinorUnits, cancellationToken)
            .ConfigureAwait(false) ?? 0;

        return new ClearingStatistics(balance, sent.Settling, sent.Completed, received, sent.Count, sent.Stuck, sent.Oldest);
    }

    private sealed record Sent(long Settling, long Completed, int Count, int Stuck, DateTime? Oldest)
    {
        public static readonly Sent None = new(0, 0, 0, 0, null);
    }
}
