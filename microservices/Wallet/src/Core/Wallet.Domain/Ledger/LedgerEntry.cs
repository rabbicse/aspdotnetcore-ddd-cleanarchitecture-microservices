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

    /// <summary>
    /// The shard's clearing account (internal, like a bank's settlement account): the other side of each leg of a
    /// transfer that settles in two steps (docs/design/11-postgres-sharding-plan.md, section 4). The debit leg credits
    /// it on the sender's shard, the credit leg (or a refund) debits it, so it nets to zero once every transfer settled.
    /// </summary>
    Clearing,
}

/// <summary>What a posting was for.</summary>
public enum PostingKind
{
    TopUp,
    Transfer,
    Withdrawal,

    /// <summary>A two-leg transfer whose credit was refused: its debit leg is reversed (clearing −, sender +).</summary>
    TransferRefund,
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

    /// <summary>
    /// The posting this line belongs to; for a top-up, the top-up id; for a transfer (either leg), the transfer id; for
    /// a refund, <see cref="Posting.RefundIdOf"/> the transfer id.
    /// </summary>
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

    /// <summary>
    /// The debit leg of a transfer that settles in two steps, on the sender's shard: the sender's wallet is debited, the
    /// shard's clearing account credited. Same posting id as the transfer (each leg is a balanced posting of its own).
    /// </summary>
    public static Posting TransferDebit(Guid transferId, Guid senderWalletId, Money amount, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(amount);
        return Create(transferId, PostingKind.Transfer, now,
            (LedgerAccount.Wallet, senderWalletId, -amount.MinorUnits),
            (LedgerAccount.Clearing, null, amount.MinorUnits));
    }

    /// <summary>
    /// The credit leg of a transfer that settles in two steps, on the recipient's shard: that shard's clearing account
    /// is debited, the recipient's wallet credited. Same posting id as the transfer.
    /// </summary>
    public static Posting TransferCredit(Guid transferId, Guid recipientWalletId, Money amount, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(amount);
        return Create(transferId, PostingKind.Transfer, now,
            (LedgerAccount.Clearing, null, -amount.MinorUnits),
            (LedgerAccount.Wallet, recipientWalletId, amount.MinorUnits));
    }

    /// <summary>
    /// A refused credit reversed on the sender's shard: the clearing account is debited, the sender's wallet credited
    /// back. Its posting id is <see cref="RefundIdOf"/> the transfer, so a second refund is refused by the ledger's
    /// unique (posting, wallet) index like any posting appended twice.
    /// </summary>
    public static Posting TransferRefund(Guid transferId, Guid senderWalletId, Money amount, DateTime now)
    {
        ArgumentNullException.ThrowIfNull(amount);
        return Create(RefundIdOf(transferId), PostingKind.TransferRefund, now,
            (LedgerAccount.Clearing, null, -amount.MinorUnits),
            (LedgerAccount.Wallet, senderWalletId, amount.MinorUnits));
    }

    /// <summary>
    /// The posting id of a transfer's refund: derived from the transfer id (SHA-256, a UUIDv8), always the same for one
    /// transfer. The transfer id's version byte and the two bits after it are kept, so a sharded transfer's refund
    /// carries the same virtual shard.
    /// </summary>
    public static Guid RefundIdOf(Guid transferId)
    {
        Span<byte> source = stackalloc byte[16];
        transferId.TryWriteBytes(source, bigEndian: true, out _);
        Span<byte> input = stackalloc byte[23];
        "refund:"u8.CopyTo(input);
        source.CopyTo(input[7..]);
        Span<byte> hash = stackalloc byte[32];
        System.Security.Cryptography.SHA256.HashData(input, hash);

        var bytes = hash[..16];
        bytes[6] = (byte)(0x80 | (source[6] & 0x0F));                 // version 8, the transfer's top rand_a bits
        bytes[7] = (byte)((source[7] & 0xC0) | (bytes[7] & 0x3F));    // ... and the two after them (its vshard)
        bytes[8] = (byte)(0x80 | (bytes[8] & 0x3F));                  // variant 10
        return new Guid(bytes, bigEndian: true);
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
