using Mehedi.Core.SharedKernel;
using Wallet.Domain.SeedWork;
using Wallet.Domain.Wallets;

namespace Wallet.Domain.Ledger;

/// <summary>The account a ledger entry is booked to.</summary>
public enum LedgerAccount
{
    /// <summary>A customer's wallet (<see cref="LedgerEntry.WalletId"/> is set).</summary>
    Wallet,

    /// <summary>Money owed by the card gateway: the other side of a top-up.</summary>
    CardGateway,

    /// <summary>Money paid out to a bank: the other side of a withdrawal.</summary>
    Bank,
}

/// <summary>What a posting was for.</summary>
public enum PostingKind
{
    TopUp,
    Transfer,
    Withdrawal,
}

/// <summary>
/// One line of the double-entry ledger: append only, never changed. Credits are positive, debits negative; the entries
/// of one posting (<see cref="PostingId"/>) sum to zero, so the ledger always balances (<see cref="Posting"/>).
/// </summary>
public sealed class LedgerEntry : BaseEntity<Guid>
{
    /// <summary>For EF Core.</summary>
    private LedgerEntry() { }

    internal LedgerEntry(
        Guid id, Guid postingId, PostingKind kind, LedgerAccount account, Guid? walletId, long amountMinor,
        string currency, DateTime createdOn) : base(id)
    {
        PostingId = postingId;
        Kind = kind;
        Account = account;
        WalletId = walletId;
        AmountMinor = amountMinor;
        Currency = currency;
        CreatedOn = createdOn;
    }

    /// <summary>The posting this line belongs to; for a top-up, the top-up id.</summary>
    public Guid PostingId { get; private set; }

    public PostingKind Kind { get; private set; }

    public LedgerAccount Account { get; private set; }

    /// <summary>The wallet, for <see cref="LedgerAccount.Wallet"/> lines; null for external accounts.</summary>
    public Guid? WalletId { get; private set; }

    /// <summary>Signed minor units: positive is a credit to <see cref="Account"/>, negative a debit.</summary>
    public long AmountMinor { get; private set; }

    public string Currency { get; private set; } = Money.Bdt;

    public DateTime CreatedOn { get; private set; }

    protected override Guid GenerateNewId() => Guid.NewGuid();
}

/// <summary>
/// A balanced set of ledger entries for one business event. The constructor refuses a posting that does not sum to
/// zero, so an unbalanced posting cannot exist.
/// </summary>
public sealed class Posting
{
    private Posting(Guid id, PostingKind kind, IReadOnlyList<LedgerEntry> entries)
    {
        Id = id;
        Kind = kind;
        Entries = entries;
    }

    public Guid Id { get; }

    public PostingKind Kind { get; }

    public IReadOnlyList<LedgerEntry> Entries { get; }

    /// <summary>A top-up: the wallet is credited, the card gateway debited.</summary>
    public static Posting TopUp(Guid topUpId, Guid walletId, Money amount, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(amount);
        return Create(topUpId, PostingKind.TopUp, now,
            (LedgerAccount.Wallet, walletId, amount.MinorUnits),
            (LedgerAccount.CardGateway, null, -amount.MinorUnits));
    }

    /// <summary>A P2P transfer: the sender's wallet is debited, the recipient's credited.</summary>
    /// <exception cref="DomainException">Both sides are the same wallet.</exception>
    public static Posting Transfer(Guid transferId, Guid senderWalletId, Guid recipientWalletId, Money amount, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(amount);
        if (senderWalletId == recipientWalletId)
        {
            throw new DomainException("A transfer needs two different wallets.");
        }

        return Create(transferId, PostingKind.Transfer, now,
            (LedgerAccount.Wallet, senderWalletId, -amount.MinorUnits),
            (LedgerAccount.Wallet, recipientWalletId, amount.MinorUnits));
    }

    /// <summary>A withdrawal: the wallet is debited, the bank (the money paid out) credited.</summary>
    public static Posting Withdrawal(Guid withdrawalId, Guid walletId, Money amount, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(amount);
        return Create(withdrawalId, PostingKind.Withdrawal, now,
            (LedgerAccount.Wallet, walletId, -amount.MinorUnits),
            (LedgerAccount.Bank, null, amount.MinorUnits));
    }

    private static Posting Create(
        Guid postingId, PostingKind kind, DateTime now, params (LedgerAccount Account, Guid? WalletId, long Amount)[] lines)
    {
        if (lines.Sum(line => line.Amount) != 0)
        {
            throw new DomainException("A posting must sum to zero.");
        }

        if (lines.Any(line => line.Amount == 0))
        {
            throw new DomainException("A posting has no zero lines.");
        }

        var entries = lines
            .Select(line => new LedgerEntry(Guid.NewGuid(), postingId, kind, line.Account, line.WalletId, line.Amount, Money.Bdt, now))
            .ToList();
        return new Posting(postingId, kind, entries);
    }
}
