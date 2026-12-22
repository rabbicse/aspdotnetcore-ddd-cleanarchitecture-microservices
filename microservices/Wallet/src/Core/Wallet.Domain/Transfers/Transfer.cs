using Wallet.Domain.Ledger;
using Wallet.Domain.SeedWork;
using Wallet.Domain.Wallets;

namespace Wallet.Domain.Transfers;

/// <summary>Where a P2P transfer stands (docs/wallet/diagrams/transfer-lifecycle).</summary>
public enum TransferStatus
{
    /// <summary>The sender's money is on hold; Screening has not answered yet.</summary>
    Screening,

    /// <summary>Screening cleared it: the hold was captured and both wallets were posted.</summary>
    Completed,

    /// <summary>
    /// Screening flagged it (or did not answer in time): the hold was released (compensation) and nothing moved. Or the
    /// recipient's wallet could not receive it (<see cref="Transfer.RecipientUnavailableReason"/>): the hold was released,
    /// or, after the debit leg, the money was refunded to the sender.
    /// </summary>
    Rejected,

    /// <summary>
    /// Cleared and settling in two steps (docs/design/11-postgres-sharding-plan.md, section 4): the sender was debited
    /// into the clearing account on the sender's shard; the credit leg on the recipient's shard has not answered yet.
    /// </summary>
    Settling,
}

/// <summary>
/// A peer-to-peer transfer and the state of its orchestrated saga (cases 4 and 5). Wallet owns the process: the
/// transfer places a hold on the sender, waits for Screening, then either posts both wallets or releases the hold.
/// The transfer survives restarts because it is stored. The same result again changes nothing; a contradicting one
/// changes nothing either and is only reported (<see cref="TransitionOutcome.Contradicted"/>).
/// </summary>
/// <remarks>
/// <para>A cleared transfer settles one of two ways. When both wallets are in one physical shard (and the two-leg path
/// is not forced), <see cref="Complete"/> posts both in one transaction: the transfer, both wallets, the ledger and
/// the recipient's <see cref="TransferReceipt"/>. Otherwise it settles in two legs, each a local transaction on one
/// shard: <see cref="StartSettlement"/> debits the sender into the clearing account (<see cref="TransferStatus.Settling"/>),
/// the credit leg (<see cref="TransferReceipt.Credit"/>) runs on the recipient's shard, and its answer either
/// completes the transfer (<see cref="ConfirmCredit"/>) or refunds the sender (<see cref="Refund"/>). Either way a
/// recipient whose wallet is no longer active does not receive it (<see cref="RecipientUnavailableReason"/>).</para>
/// <para>See "Decisions" in docs/wallet/README.md.</para>
/// </remarks>
public sealed class Transfer : AggregateRoot<Guid>
{
    /// <summary>The longest reason code kept from Screening.</summary>
    public const int MaxReasonLength = 100;

    /// <summary>
    /// Wallet's own reason code for a transfer Screening did not answer in time (<c>Sagas:TransferTimeout</c>): the hold
    /// is released as for a flagged transfer.
    /// </summary>
    public const string ScreeningTimeoutReason = "screening-timeout";

    /// <summary>
    /// Wallet's own reason code for a cleared transfer the recipient's wallet could not receive (suspended or closed
    /// since the transfer was accepted): the hold is released, or the debit leg refunded.
    /// </summary>
    public const string RecipientUnavailableReason = "recipient-unavailable";

    /// <summary>For EF Core.</summary>
    private Transfer() { }

    private Transfer(
        Guid id, WalletAccount sender, WalletAccount recipient, Money amount, Guid holdId, DateTime now) : base(id)
    {
        FromWalletId = sender.Id;
        SenderCustomerId = sender.CustomerId;
        ToWalletId = recipient.Id;
        RecipientCustomerId = recipient.CustomerId;
        Amount = amount;
        HoldId = holdId;
        Status = TransferStatus.Screening;
        CreatedOn = now;
        UpdatedOn = now;
    }

    public Guid FromWalletId { get; private set; }

    public Guid SenderCustomerId { get; private set; }

    public Guid ToWalletId { get; private set; }

    public Guid RecipientCustomerId { get; private set; }

    public Money Amount { get; private set; } = Money.Zero;

    /// <summary>The hold on the sender's wallet that reserves <see cref="Amount"/>.</summary>
    public Guid HoldId { get; private set; }

    public TransferStatus Status { get; private set; }

    /// <summary>Screening's reason code when <see cref="TransferStatus.Rejected"/>; null otherwise.</summary>
    public string? RejectionReason { get; private set; }

    public DateTime CreatedOn { get; private set; }

    /// <summary>When its status last changed (for a settling transfer: when the debit leg ran).</summary>
    public DateTime UpdatedOn { get; private set; }

    /// <summary>Whether it settles (or settled) in two legs through the clearing accounts.</summary>
    public bool ViaClearing { get; private set; }

    /// <summary>When the credit leg was last asked for (<see cref="TransferStatus.Settling"/>); null before.</summary>
    public DateTime? CreditRequestedOn { get; private set; }

    /// <summary>How many times the credit leg was asked for again (<see cref="RequestCreditAgain"/>).</summary>
    public int CreditResends { get; private set; }

    /// <summary>Completed or rejected: the saga is over and later results change nothing.</summary>
    public bool IsFinished => Status is TransferStatus.Completed or TransferStatus.Rejected;

    // Screening cleared it: settling, completed, or rejected afterwards because the recipient could not receive it.
    private bool WasCleared =>
        Status is TransferStatus.Settling or TransferStatus.Completed || ViaClearing || RejectionReason == RecipientUnavailableReason;

    /// <summary>
    /// Starts a transfer: places a hold for <paramref name="amount"/> on the sender (the available balance drops, the
    /// balance does not) and asks for screening (<see cref="TransferRequestedDomainEvent"/>). Both wallets must be
    /// active.
    /// </summary>
    /// <exception cref="DomainException">
    /// Same wallet, zero amount, a wallet that is not active, or not enough available balance.
    /// </exception>
    public static Transfer Request(
        Guid transferId, WalletAccount sender, WalletAccount recipient, Money amount, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(sender);
        ArgumentNullException.ThrowIfNull(recipient);
        ArgumentNullException.ThrowIfNull(amount);
        ArgumentNullException.ThrowIfNull(clock);
        if (transferId == Guid.Empty)
        {
            throw new DomainException("A transfer needs an id.");
        }

        if (sender.Id == recipient.Id)
        {
            throw new DomainException("A transfer needs two different wallets.");
        }

        if (amount.IsZero)
        {
            throw new DomainException("A transfer must be more than zero.");
        }

        sender.EnsureActive("move money out");
        if (!recipient.IsActive)
        {
            throw new DomainException("The recipient's wallet is not active: it cannot receive a transfer.");
        }

        var hold = sender.PlaceHold(Guid.NewGuid(), amount, HoldReason.Transfer, transferId, clock);
        var now = clock.GetUtcNow().UtcDateTime;
        var transfer = new Transfer(transferId, sender, recipient, amount, hold.Id, now);
        transfer.AddDomainEvent(new TransferRequestedDomainEvent(
            transferId, sender.Id, sender.CustomerId, recipient.Id, recipient.CustomerId,
            amount.MinorUnits, amount.Currency, now));
        return transfer;
    }

    /// <summary>
    /// Screening cleared the transfer and both wallets are in one physical shard: settles it in one transaction. Captures
    /// the hold (the sender's balance drops), credits the recipient and returns the ledger posting (sender −,
    /// recipient +) and the recipient's receipt to add in the same unit of work. A recipient whose wallet is no longer
    /// active receives nothing: the hold is released and the transfer rejected (<see cref="RecipientUnavailableReason"/>),
    /// with a refused receipt. A transfer already settling or completed changes nothing
    /// (<see cref="TransitionOutcome.AlreadyDone"/>), a rejected one neither (<see cref="TransitionOutcome.Contradicted"/>).
    /// </summary>
    /// <exception cref="DomainException">The wallets are not the transfer's.</exception>
    public TransferSettlement Complete(WalletAccount sender, WalletAccount recipient, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (ClearedAnswer() is { } answer)
        {
            return TransferSettlement.Unchanged(answer);
        }

        EnsureWallets(sender, recipient);
        var now = clock.GetUtcNow().UtcDateTime;
        if (!recipient.IsActive)
        {
            sender.ReleaseHold(HoldId, clock);
            Finish(TransferStatus.Rejected, RecipientUnavailableReason, now);
            return TransferSettlement.Applied(null, TransferReceipt.Refused(this, RecipientUnavailableReason, now));
        }

        var captured = sender.CaptureHold(HoldId, clock);
        recipient.ReceiveTransfer(Id, captured, clock);
        Finish(TransferStatus.Completed, null, now);
        return TransferSettlement.Applied(
            Posting.Transfer(Id, FromWalletId, ToWalletId, captured, now), TransferReceipt.Credited(this, now));
    }

    /// <summary>
    /// Screening cleared the transfer and it settles in two legs: the debit leg, on the sender's shard. Captures the
    /// hold (the sender's balance drops), returns the posting (sender −, clearing +) to append in the same unit of work,
    /// moves to <see cref="TransferStatus.Settling"/> and asks the recipient's shard for the credit leg
    /// (<see cref="TransferCreditRequestedDomainEvent"/>). A transfer already settling or completed changes nothing
    /// (<see cref="TransitionOutcome.AlreadyDone"/>), a rejected one neither (<see cref="TransitionOutcome.Contradicted"/>).
    /// </summary>
    /// <exception cref="DomainException">The wallet is not the sender's.</exception>
    public TransferSettlement StartSettlement(WalletAccount sender, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(sender);
        ArgumentNullException.ThrowIfNull(clock);
        if (ClearedAnswer() is { } answer)
        {
            return TransferSettlement.Unchanged(answer);
        }

        EnsureSender(sender);
        var captured = sender.CaptureHold(HoldId, clock);
        var now = clock.GetUtcNow().UtcDateTime;
        Status = TransferStatus.Settling;
        ViaClearing = true;
        CreditRequestedOn = now;
        UpdatedOn = now;
        BumpVersion();
        AddDomainEvent(CreditRequested(now));
        return TransferSettlement.Applied(Posting.TransferDebit(Id, FromWalletId, captured, now), null);
    }

    /// <summary>
    /// The recipient's shard credited the recipient (the credit leg's answer): the transfer is
    /// <see cref="TransferStatus.Completed"/> (<see cref="TransferCompletedDomainEvent"/>, as for one transaction). The
    /// same answer again changes nothing (<see cref="TransitionOutcome.AlreadyDone"/>); for a transfer that is not
    /// settling it contradicts (<see cref="TransitionOutcome.Contradicted"/>).
    /// </summary>
    public TransitionOutcome ConfirmCredit(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (Status != TransferStatus.Settling)
        {
            return Status == TransferStatus.Completed && ViaClearing ? TransitionOutcome.AlreadyDone : TransitionOutcome.Contradicted;
        }

        Finish(TransferStatus.Completed, null, clock.GetUtcNow().UtcDateTime);
        return TransitionOutcome.Applied;
    }

    /// <summary>
    /// The recipient's shard refused the credit (the recipient's wallet could not receive it): the debit leg is reversed
    /// on the sender's shard. Credits the sender back, returns the refund posting (clearing −, sender +) to append in
    /// the same unit of work and rejects the transfer with the refusal's reason (<see cref="TransferRejectedDomainEvent"/>).
    /// The same answer again changes nothing (<see cref="TransitionOutcome.AlreadyDone"/>); for a transfer that is not
    /// settling it contradicts (<see cref="TransitionOutcome.Contradicted"/>).
    /// </summary>
    /// <exception cref="DomainException">The wallet is not the sender's.</exception>
    public TransferSettlement Refund(WalletAccount sender, string reasonCode, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(sender);
        ArgumentNullException.ThrowIfNull(clock);
        if (Status != TransferStatus.Settling)
        {
            return TransferSettlement.Unchanged(Status == TransferStatus.Rejected && ViaClearing
                ? TransitionOutcome.AlreadyDone
                : TransitionOutcome.Contradicted);
        }

        EnsureSender(sender);
        sender.ReceiveRefund(Id, Amount, clock);
        var now = clock.GetUtcNow().UtcDateTime;
        Finish(TransferStatus.Rejected, ReasonCode.Normalize(reasonCode, MaxReasonLength), now);
        return TransferSettlement.Applied(Posting.TransferRefund(Id, FromWalletId, Amount, now), null);
    }

    /// <summary>
    /// The credit leg has not answered since <paramref name="cutoff"/>: asks for it again
    /// (<see cref="TransferCreditRequestedDomainEvent"/>, a new event id; the credit leg is idempotent on the transfer
    /// id, so a credit that already happened is only answered again). Never reverses the debit leg: the credit may have
    /// happened and only its answer be late. Not settling changes nothing; not due yet, or asked for again
    /// <paramref name="maxResends"/> times already, neither (<see cref="TransitionOutcome.NotDue"/>).
    /// </summary>
    public TransitionOutcome RequestCreditAgain(DateTime cutoff, int maxResends, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (Status != TransferStatus.Settling)
        {
            return IsFinished ? TransitionOutcome.AlreadyDone : TransitionOutcome.Contradicted;
        }

        if (!IsCreditRequestDue(cutoff) || CreditResends >= maxResends)
        {
            return TransitionOutcome.NotDue;
        }

        // UpdatedOn stays: it is when the transfer entered Settling, which the stuck metric measures from.
        var now = clock.GetUtcNow().UtcDateTime;
        CreditResends++;
        CreditRequestedOn = now;
        BumpVersion();
        AddDomainEvent(CreditRequested(now));
        return TransitionOutcome.Applied;
    }

    /// <summary>Whether it is settling and its credit leg was last asked for at or before <paramref name="cutoff"/>.</summary>
    public bool IsCreditRequestDue(DateTime cutoff) =>
        Status == TransferStatus.Settling && (CreditRequestedOn ?? UpdatedOn) <= cutoff;

    /// <summary>
    /// Screening flagged the transfer (compensation): releases the hold on the sender. Nothing moves. A transfer Screening
    /// already rejected changes nothing (<see cref="TransitionOutcome.AlreadyDone"/>); a cleared one (settling,
    /// completed, or refunded) neither (<see cref="TransitionOutcome.Contradicted"/>).
    /// </summary>
    /// <exception cref="DomainException">The wallet is not the sender's.</exception>
    public TransitionOutcome Reject(WalletAccount sender, string reasonCode, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(sender);
        ArgumentNullException.ThrowIfNull(clock);
        if (FlaggedAnswer() is { } answer)
        {
            return answer;
        }

        EnsureSender(sender);
        sender.ReleaseHold(HoldId, clock);
        Finish(TransferStatus.Rejected, ReasonCode.Normalize(reasonCode, MaxReasonLength), clock.GetUtcNow().UtcDateTime);
        return TransitionOutcome.Applied;
    }

    /// <summary>
    /// Screening did not answer within <paramref name="timeout"/>: the transfer is rejected with
    /// <see cref="ScreeningTimeoutReason"/> and the hold released (compensation), as for a flagged transfer. A transfer
    /// not that old yet changes nothing (<see cref="TransitionOutcome.NotDue"/>), nor does a finished one. A screening
    /// result that arrives later changes nothing either.
    /// </summary>
    /// <exception cref="DomainException">The wallet is not the sender's.</exception>
    public TransitionOutcome Expire(WalletAccount sender, TimeSpan timeout, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (FlaggedAnswer() is { } answer)
        {
            return answer;
        }

        if (!HasTimedOut(clock.GetUtcNow().UtcDateTime - timeout))
        {
            return TransitionOutcome.NotDue;
        }

        return Reject(sender, ScreeningTimeoutReason, clock);
    }

    /// <summary>Whether the transfer is still waiting for Screening and was requested at or before <paramref name="cutoff"/>.</summary>
    public bool HasTimedOut(DateTime cutoff) => Status == TransferStatus.Screening && CreatedOn <= cutoff;

    // Null while in Screening (clearing may run); otherwise how the transfer answers Screening clearing it (again).
    private TransitionOutcome? ClearedAnswer() => Status == TransferStatus.Screening ? null
        : WasCleared ? TransitionOutcome.AlreadyDone
        : TransitionOutcome.Contradicted;

    // Null while in Screening (rejecting may run); otherwise how the transfer answers Screening flagging it (again).
    private TransitionOutcome? FlaggedAnswer() => Status == TransferStatus.Screening ? null
        : WasCleared ? TransitionOutcome.Contradicted
        : TransitionOutcome.AlreadyDone;

    // Completed or rejected, with the event the outcome publishes.
    private void Finish(TransferStatus status, string? rejectionReason, DateTime now)
    {
        Status = status;
        RejectionReason = rejectionReason;
        UpdatedOn = now;
        BumpVersion();
        AddDomainEvent(status == TransferStatus.Completed
            ? new TransferCompletedDomainEvent(
                Id, FromWalletId, SenderCustomerId, ToWalletId, RecipientCustomerId, Amount.MinorUnits, Amount.Currency, now)
            : new TransferRejectedDomainEvent(
                Id, FromWalletId, SenderCustomerId, Amount.MinorUnits, Amount.Currency, rejectionReason!, now));
    }

    private TransferCreditRequestedDomainEvent CreditRequested(DateTime now) => new(
        Id, FromWalletId, SenderCustomerId, ToWalletId, RecipientCustomerId, Amount.MinorUnits, Amount.Currency, now);

    private void EnsureSender(WalletAccount sender)
    {
        if (sender.Id != FromWalletId)
        {
            throw new DomainException("The wallet is not the transfer's sender.");
        }
    }

    private void EnsureWallets(WalletAccount sender, WalletAccount recipient)
    {
        ArgumentNullException.ThrowIfNull(sender);
        ArgumentNullException.ThrowIfNull(recipient);
        if (sender.Id != FromWalletId || recipient.Id != ToWalletId)
        {
            throw new DomainException("The wallets are not the transfer's sender and recipient.");
        }
    }

    protected override Guid GenerateNewId() => Guid.NewGuid();
}

/// <summary>Port for <see cref="Transfer"/>.</summary>
public interface ITransferRepository
{
    Task<Transfer?> GetAsync(Guid transferId, CancellationToken cancellationToken);

    /// <summary>
    /// The ids of up to <paramref name="limit"/> transfers still waiting for Screening that were requested at or before
    /// <paramref name="cutoff"/>, oldest first.
    /// </summary>
    Task<IReadOnlyList<Guid>> FindWaitingSinceAsync(DateTime cutoff, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// The ids of up to <paramref name="limit"/> transfers settling whose credit leg was last asked for at or before
    /// <paramref name="cutoff"/> and asked for again fewer than <paramref name="maxResends"/> times, oldest ask first.
    /// </summary>
    Task<IReadOnlyList<Guid>> FindCreditRequestsDueAsync(DateTime cutoff, int maxResends, int limit, CancellationToken cancellationToken);

    void Add(Transfer transfer);
}
