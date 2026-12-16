namespace Wallet.Domain.Ledger;

/// <summary>The append-only ledger (port). Entries are saved by the same unit of work as the wallet change.</summary>
public interface ILedger
{
    void Append(Posting posting);

    /// <summary>A wallet's entries, newest first.</summary>
    Task<IReadOnlyList<LedgerEntry>> GetEntriesAsync(Guid walletId, int limit, CancellationToken cancellationToken);
}
