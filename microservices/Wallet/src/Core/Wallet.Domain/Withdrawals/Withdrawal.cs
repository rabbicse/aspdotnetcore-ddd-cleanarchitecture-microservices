using Wallet.Domain.Ledger;
using Wallet.Domain.SeedWork;
using Wallet.Domain.Wallets;

namespace Wallet.Domain.Withdrawals;

/// <summary>Where a withdrawal stands (docs/wallet/diagrams/withdrawal-lifecycle).</summary>
public enum WithdrawalStatus
{
    /// <summary>The money is on hold; Payout is paying it out.</summary>
    PayoutPending,

    /// <summary>The bank paid out: the hold was captured and the wallet debited.</summary>
    Completed,

    /// <summary>The payout failed: the hold was released (compensation). Nothing left the wallet.</summary>
    Failed,
}

/// <summary>
/// A withdrawal to a bank account and the state of its orchestrated saga (case 6): a hold on the wallet, a payout
/// request to Payout, then capture (the bank paid) or release (the bank failed). The same result again changes
/// nothing; a contradicting one changes nothing either and is only reported (<see cref="TransitionOutcome.Contradicted"/>).
/// </summary>
public sealed class Withdrawal : AggregateRoot<Guid>
{
    /// <summary>The longest bank account reference accepted.</summary>
    public const int MaxBankAccountRefLength = 64;

    /// <summary>The longest reason code kept from Payout.</summary>
    public const int MaxReasonLength = 100;

    /// <summary>For EF Core.</summary>
    private Withdrawal() { }

    private Withdrawal(Guid id, WalletAccount wallet, Money amount, string bankAccountRef, Guid holdId, DateTime now)
        : base(id)
    {
        WalletId = wallet.Id;
        CustomerId = wallet.CustomerId;
        Amount = amount;
        BankAccountRef = bankAccountRef;
        HoldId = holdId;
        Status = WithdrawalStatus.PayoutPending;
        CreatedOn = now;
        UpdatedOn = now;
    }

    public Guid WalletId { get; private set; }

    public Guid CustomerId { get; private set; }

    public Money Amount { get; private set; } = Money.Zero;

    /// <summary>
    /// An opaque reference to the destination the customer registered (sent to Payout as <c>beneficiaryRef</c>), not
    /// an account number.
    /// </summary>
    public string BankAccountRef { get; private set; } = string.Empty;

    /// <summary>The hold on the wallet that reserves <see cref="Amount"/>.</summary>
    public Guid HoldId { get; private set; }

    public WithdrawalStatus Status { get; private set; }

    /// <summary>Payout's reason code when <see cref="WithdrawalStatus.Failed"/>; null otherwise.</summary>
    public string? FailureReason { get; private set; }

    public DateTime CreatedOn { get; private set; }

    public DateTime UpdatedOn { get; private set; }

    /// <summary>Completed or failed: the saga is over and later results change nothing.</summary>
    public bool IsFinished => Status != WithdrawalStatus.PayoutPending;

    /// <summary>
    /// Starts a withdrawal: places a hold for <paramref name="amount"/> on the wallet and asks Payout to pay it out
    /// (<see cref="WithdrawalRequestedDomainEvent"/>). The wallet must be active.
    /// </summary>
    /// <exception cref="DomainException">
    /// Zero amount, a missing or too long reference, the wallet is not active, or not enough available balance.
    /// </exception>
    public static Withdrawal Request(
        Guid withdrawalId, WalletAccount wallet, Money amount, string bankAccountRef, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(wallet);
        ArgumentNullException.ThrowIfNull(amount);
        ArgumentNullException.ThrowIfNull(clock);
        if (withdrawalId == Guid.Empty)
        {
            throw new DomainException("A withdrawal needs an id.");
        }

        if (amount.IsZero)
        {
            throw new DomainException("A withdrawal must be more than zero.");
        }

        if (string.IsNullOrWhiteSpace(bankAccountRef) || bankAccountRef.Trim().Length > MaxBankAccountRefLength)
        {
            throw new DomainException($"A withdrawal needs a bank account reference of at most {MaxBankAccountRefLength} characters.");
        }

        var hold = wallet.PlaceHold(Guid.NewGuid(), amount, HoldReason.Withdrawal, withdrawalId, clock);
        var now = clock.GetUtcNow().UtcDateTime;
        var withdrawal = new Withdrawal(withdrawalId, wallet, amount, bankAccountRef.Trim(), hold.Id, now);
        withdrawal.AddDomainEvent(new WithdrawalRequestedDomainEvent(
            withdrawalId, wallet.Id, wallet.CustomerId, amount.MinorUnits, amount.Currency, withdrawal.BankAccountRef, now));
        return withdrawal;
    }

    /// <summary>
    /// The bank paid out: captures the hold (the balance drops) and returns the ledger posting (wallet −, bank +) to
    /// append in the same unit of work. A completed withdrawal changes nothing (<see cref="Settlement.AlreadyDone"/>), a
    /// failed one neither (<see cref="Settlement.Contradicted"/>).
    /// </summary>
    /// <exception cref="DomainException">The wallet is not the withdrawal's.</exception>
    public Settlement Complete(WalletAccount wallet, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(wallet);
        ArgumentNullException.ThrowIfNull(clock);
        if (FinishedAnswer(WithdrawalStatus.Completed) is { } answer)
        {
            return Settlement.Unchanged(answer);
        }

        EnsureOwnWallet(wallet);

        var captured = wallet.CaptureHold(HoldId, clock);
        var now = clock.GetUtcNow().UtcDateTime;
        Status = WithdrawalStatus.Completed;
        UpdatedOn = now;
        BumpVersion();
        AddDomainEvent(new WithdrawalCompletedDomainEvent(Id, WalletId, CustomerId, Amount.MinorUnits, Amount.Currency, now));
        return Settlement.Posted(Posting.Withdrawal(Id, WalletId, captured, now));
    }

    /// <summary>
    /// The payout failed (compensation): releases the hold. Nothing leaves the wallet. A failed withdrawal changes
    /// nothing (<see cref="TransitionOutcome.AlreadyDone"/>), a completed one neither
    /// (<see cref="TransitionOutcome.Contradicted"/>).
    /// </summary>
    /// <exception cref="DomainException">The wallet is not the withdrawal's.</exception>
    public TransitionOutcome Fail(WalletAccount wallet, string reasonCode, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(wallet);
        ArgumentNullException.ThrowIfNull(clock);
        if (FinishedAnswer(WithdrawalStatus.Failed) is { } answer)
        {
            return answer;
        }

        EnsureOwnWallet(wallet);

        wallet.ReleaseHold(HoldId, clock);
        var now = clock.GetUtcNow().UtcDateTime;
        Status = WithdrawalStatus.Failed;
        FailureReason = ReasonCode.Normalize(reasonCode, MaxReasonLength);
        UpdatedOn = now;
        BumpVersion();
        AddDomainEvent(new WithdrawalFailedDomainEvent(
            Id, WalletId, CustomerId, Amount.MinorUnits, Amount.Currency, FailureReason, now));
        return TransitionOutcome.Applied;
    }

    // Null while the payout is pending (the transition may run); otherwise how a finished withdrawal answers `outcome`.
    private TransitionOutcome? FinishedAnswer(WithdrawalStatus outcome)
    {
        if (!IsFinished)
        {
            return null;
        }

        return Status == outcome ? TransitionOutcome.AlreadyDone : TransitionOutcome.Contradicted;
    }

    private void EnsureOwnWallet(WalletAccount wallet)
    {
        if (wallet.Id != WalletId)
        {
            throw new DomainException("The wallet is not the withdrawal's.");
        }
    }

    protected override Guid GenerateNewId() => Guid.NewGuid();
}

/// <summary>Port for <see cref="Withdrawal"/>.</summary>
public interface IWithdrawalRepository
{
    Task<Withdrawal?> GetAsync(Guid withdrawalId, CancellationToken cancellationToken);

    /// <summary>
    /// The withdrawals from <paramref name="walletId"/>, newest first (then by id), skipping <paramref name="offset"/>
    /// and returning at most <paramref name="limit"/>.
    /// </summary>
    Task<IReadOnlyList<Withdrawal>> ListByWalletAsync(Guid walletId, int offset, int limit, CancellationToken cancellationToken);

    void Add(Withdrawal withdrawal);
}
