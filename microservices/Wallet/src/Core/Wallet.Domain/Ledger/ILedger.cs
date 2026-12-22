namespace Wallet.Domain.Ledger;

/// <summary>The append-only ledger (port). Entries are saved by the same unit of work as the wallet change.</summary>
public interface ILedger
{
    void Append(Posting posting);
}
