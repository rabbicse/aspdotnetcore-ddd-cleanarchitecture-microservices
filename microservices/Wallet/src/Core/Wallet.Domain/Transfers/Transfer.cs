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

    /// <summary>Screening flagged it: the hold was released (compensation). Nothing moved.</summary>
    Rejected,
}

/// <summary>
/// A peer-to-peer transfer and the state of its orchestrated saga (cases 4 and 5). Wallet owns the process: the
/// transfer places a hold on the sender, waits for Screening, then either posts both wallets or releases the hold.
/// The transfer survives restarts because it is stored. The same result again changes nothing; a contradicting one
/// changes nothing either and is only reported (<see cref="TransitionOutcome.Contradicted"/>).
/// </summary>
/// <remarks>
/// <see cref="Complete"/> and <see cref="Reject"/> change the wallets they are given as well as the transfer: both
/// wallets live in the Wallet database, so the unit of work commits them, the ledger and the transfer in one
/// transaction (see "Decisions" in docs/wallet/README.md).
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

    public DateTime UpdatedOn { get; private set; }

    /// <summary>Completed or rejected: the saga is over and later results change nothing.</summary>
    public bool IsFinished => Status != TransferStatus.Screening;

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
    /// Screening cleared the transfer: captures the hold (the sender's balance drops), credits the recipient (whatever
    /// its status by now: the transfer was accepted) and returns the ledger posting (sender −, recipient +) to append in
    /// the same unit of work. A completed transfer changes nothing (<see cref="Settlement.AlreadyDone"/>), a rejected one
    /// neither (<see cref="Settlement.Contradicted"/>).
    /// </summary>
    /// <exception cref="DomainException">The wallets are not the transfer's.</exception>
    public Settlement Complete(WalletAccount sender, WalletAccount recipient, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (FinishedAnswer(TransferStatus.Completed) is { } answer)
        {
            return Settlement.Unchanged(answer);
        }

        EnsureWallets(sender, recipient);

        var captured = sender.CaptureHold(HoldId, clock);
        recipient.ReceiveTransfer(Id, captured, clock);

        var now = clock.GetUtcNow().UtcDateTime;
        Status = TransferStatus.Completed;
        UpdatedOn = now;
        BumpVersion();
        AddDomainEvent(new TransferCompletedDomainEvent(
            Id, FromWalletId, SenderCustomerId, ToWalletId, RecipientCustomerId, Amount.MinorUnits, Amount.Currency, now));
        return Settlement.Posted(Posting.Transfer(Id, FromWalletId, ToWalletId, captured, now));
    }

    /// <summary>
    /// Screening flagged the transfer (compensation): releases the hold on the sender. Nothing moves. A rejected transfer
    /// changes nothing (<see cref="TransitionOutcome.AlreadyDone"/>), a completed one neither
    /// (<see cref="TransitionOutcome.Contradicted"/>).
    /// </summary>
    /// <exception cref="DomainException">The wallet is not the sender's.</exception>
    public TransitionOutcome Reject(WalletAccount sender, string reasonCode, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(sender);
        ArgumentNullException.ThrowIfNull(clock);
        if (FinishedAnswer(TransferStatus.Rejected) is { } answer)
        {
            return answer;
        }

        if (sender.Id != FromWalletId)
        {
            throw new DomainException("The wallet is not the transfer's sender.");
        }

        sender.ReleaseHold(HoldId, clock);

        var now = clock.GetUtcNow().UtcDateTime;
        Status = TransferStatus.Rejected;
        RejectionReason = ReasonCode.Normalize(reasonCode, MaxReasonLength);
        UpdatedOn = now;
        BumpVersion();
        AddDomainEvent(new TransferRejectedDomainEvent(
            Id, FromWalletId, SenderCustomerId, Amount.MinorUnits, Amount.Currency, RejectionReason, now));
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
        if (FinishedAnswer(TransferStatus.Rejected) is { } answer)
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
    public bool HasTimedOut(DateTime cutoff) => !IsFinished && CreatedOn <= cutoff;

    // Null while in Screening (the transition may run); otherwise how a finished transfer answers a request for `outcome`.
    private TransitionOutcome? FinishedAnswer(TransferStatus outcome)
    {
        if (!IsFinished)
        {
            return null;
        }

        return Status == outcome ? TransitionOutcome.AlreadyDone : TransitionOutcome.Contradicted;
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
    /// The transfers <paramref name="walletId"/> sent or received, newest first (then by id), skipping
    /// <paramref name="offset"/> and returning at most <paramref name="limit"/>.
    /// </summary>
    Task<IReadOnlyList<Transfer>> ListByWalletAsync(Guid walletId, int offset, int limit, CancellationToken cancellationToken);

    void Add(Transfer transfer);
}
