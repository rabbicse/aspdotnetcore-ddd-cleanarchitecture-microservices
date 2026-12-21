using Accounting.Domain.Monetary;
using Accounting.Domain.SeedWork;

namespace Accounting.Domain.Settlements;

/// <summary>
/// What Payout said about a withdrawal (<c>payout.succeeded.v1</c> or <c>payout.failed.v1</c>), kept because Payout's
/// events carry no amount: the bank leg (<c>payout-settled</c>) is posted once the amount is known from Wallet's own
/// withdrawal events, whichever arrives first. One per withdrawal; immutable.
/// </summary>
public sealed class PayoutOutcome : AggregateRoot<Guid>
{
    public const int MaxReasonLength = 64;

    /// <summary>For EF Core.</summary>
    private PayoutOutcome() { }

    private PayoutOutcome(Guid withdrawalId, Guid payoutId, bool succeeded, string? reasonCode, Guid eventId, DateTime occurredAt, DateTime recordedAt)
        : base(withdrawalId)
    {
        PayoutId = payoutId;
        Succeeded = succeeded;
        ReasonCode = reasonCode;
        EventId = eventId;
        OccurredAt = occurredAt;
        RecordedAt = recordedAt;
    }

    /// <summary>The withdrawal (the id).</summary>
    public Guid WithdrawalId => Id;

    public Guid PayoutId { get; private set; }

    public bool Succeeded { get; private set; }

    /// <summary><c>bank-declined</c>, <c>attempts-exhausted</c> or <c>invalid-request</c> when it failed.</summary>
    public string? ReasonCode { get; private set; }

    public Guid EventId { get; private set; }

    public DateTime OccurredAt { get; private set; }

    public DateTime RecordedAt { get; private set; }

    /// <summary>Whether a later result for the same withdrawal says the opposite. The first outcome stands; the
    /// contradiction is only logged (the reconciliation lists Payout and Wallet disagreeing).</summary>
    public bool Contradicts(bool succeeded) => Succeeded != succeeded;

    public static PayoutOutcome Record(
        Guid withdrawalId, Guid payoutId, bool succeeded, string? reasonCode, Guid eventId, DateTime occurredAt, DateTime recordedAt)
    {
        if (withdrawalId == Guid.Empty || payoutId == Guid.Empty)
        {
            throw new DomainException("A payout outcome needs the withdrawal and the payout.");
        }

        var reason = string.IsNullOrWhiteSpace(reasonCode) ? null : reasonCode.Trim();
        if (reason is { Length: > MaxReasonLength })
        {
            throw new DomainException($"A reason code is at most {MaxReasonLength} characters.");
        }

        return new PayoutOutcome(withdrawalId, payoutId, succeeded, succeeded ? null : reason, eventId,
            DateTime.SpecifyKind(occurredAt.ToUniversalTime(), DateTimeKind.Utc), DateTime.SpecifyKind(recordedAt.ToUniversalTime(), DateTimeKind.Utc));
    }

    protected override Guid GenerateNewId() => Guid.CreateVersion7();
}

/// <summary>
/// The balance Wallet reported after a top-up (<c>wallet.topped-up.v1</c>'s <c>balance</c>, holds included): the
/// checkpoint the reconciliation compares the wallet's sub-ledger with. One per top-up; immutable.
/// </summary>
public sealed class WalletBalanceReport : AggregateRoot<Guid>
{
    /// <summary>For EF Core.</summary>
    private WalletBalanceReport()
    {
        Currency = null!;
    }

    private WalletBalanceReport(Guid topUpId, Guid walletId, long balance, Currency currency, DateTime asOf) : base(topUpId)
    {
        WalletId = walletId;
        Balance = balance;
        Currency = currency;
        AsOf = asOf;
    }

    /// <summary>The top-up (the id).</summary>
    public Guid TopUpId => Id;

    public Guid WalletId { get; private set; }

    /// <summary>The wallet's balance after the top-up, minor units (Wallet's <c>Balance</c>: holds included).</summary>
    public long Balance { get; private set; }

    public Currency Currency { get; private set; }

    /// <summary>The top-up's <c>occurred-on</c>.</summary>
    public DateTime AsOf { get; private set; }

    /// <summary>The reported balance with its currency (<see cref="Balance"/> and <see cref="Currency"/>).</summary>
    public Money ReportedBalance => Money.Restore(Balance, Currency);

    /// <param name="balance">Never negative, an ISO 4217 currency: <see cref="Money"/> checked both.</param>
    public static WalletBalanceReport Record(Guid topUpId, Guid walletId, Money balance, DateTime asOf)
    {
        ArgumentNullException.ThrowIfNull(balance);
        if (topUpId == Guid.Empty || walletId == Guid.Empty)
        {
            throw new DomainException("A balance report needs the top-up and the wallet.");
        }

        return new WalletBalanceReport(topUpId, walletId, balance.Amount, balance.Currency,
            DateTime.SpecifyKind(asOf.ToUniversalTime(), DateTimeKind.Utc));
    }

    protected override Guid GenerateNewId() => Guid.CreateVersion7();
}

/// <summary>The port of the two settlement records. Insert and read only.</summary>
public interface ISettlementRepository
{
    Task<PayoutOutcome?> FindPayoutOutcomeAsync(Guid withdrawalId, CancellationToken cancellationToken = default);

    void Add(PayoutOutcome outcome);

    Task<bool> BalanceReportExistsAsync(Guid topUpId, CancellationToken cancellationToken = default);

    void Add(WalletBalanceReport report);
}
