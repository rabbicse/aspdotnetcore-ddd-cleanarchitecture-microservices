using Wallet.Domain.Ledger;
using Wallet.Domain.SeedWork;
using Wallet.Domain.Wallets;

namespace Wallet.Domain.TopUps;

/// <summary>Where a top-up stands.</summary>
public enum TopUpStatus
{
    /// <summary>Accepted; the card gateway (Partners, over Kafka) has not answered yet. Nothing is credited.</summary>
    Pending,

    /// <summary>The card was charged: the wallet was credited and the ledger posted.</summary>
    Completed,

    /// <summary>The card gateway declined the charge: nothing was taken, nothing credited.</summary>
    Declined,
}

/// <summary>What <see cref="TopUp.RequestChargeAgain"/> did.</summary>
public enum ChargeResendOutcome
{
    /// <summary>The charge was asked for again (<see cref="TopUpChargeRequestedAgainDomainEvent"/>).</summary>
    Sent,

    /// <summary>The last ask is too recent: nothing changed.</summary>
    NotDue,

    /// <summary>The top-up is completed or declined: nothing changed.</summary>
    Finished,

    /// <summary>The charge was asked for again as often as allowed: nothing changed; the top-up stays pending (alerted).</summary>
    LimitReached,
}

/// <summary>
/// A top-up from a card (case 3), asynchronous: it is stored <c>Pending</c> with its charge request
/// (<see cref="TopUpRequestedDomainEvent"/>, sent to the card gateway in Partners through Kafka), and the gateway's
/// answer completes it (the wallet is credited) or declines it. Its id is the gateway's idempotency key, so the card is
/// charged at most once. The same answer again changes nothing; a contradicting one changes nothing either and is only
/// reported (<see cref="TransitionOutcome.Contradicted"/>).
/// </summary>
/// <remarks>
/// A pending top-up is never failed on a timeout: Wallet cannot know whether the gateway approved the charge (the answer
/// may still be on its way), and failing it would leave a charged card without a credit. Instead its charge is asked for
/// again (<see cref="RequestChargeAgain"/>, a bounded number of times): the gateway answers a repeated top-up id with
/// the answer it kept. A top-up pending too long is also reported (<c>wallet.topups.pending.stuck.count</c>, alert
/// <c>TopUpsStuckPending</c>).
/// </remarks>
public sealed class TopUp : AggregateRoot<Guid>
{
    /// <summary>The longest reason code kept from the card gateway.</summary>
    public const int MaxReasonLength = 100;

    /// <summary>The longest card gateway reference kept.</summary>
    public const int MaxReferenceLength = 64;

    /// <summary>For EF Core.</summary>
    private TopUp() { }

    private TopUp(Guid id, WalletAccount wallet, Money amount, DateTime now) : base(id)
    {
        WalletId = wallet.Id;
        CustomerId = wallet.CustomerId;
        Amount = amount;
        Status = TopUpStatus.Pending;
        CreatedOn = now;
        UpdatedOn = now;
    }

    public Guid WalletId { get; private set; }

    public Guid CustomerId { get; private set; }

    public Money Amount { get; private set; } = Money.Zero;

    public TopUpStatus Status { get; private set; }

    /// <summary>The card gateway's reason code when <see cref="TopUpStatus.Declined"/>; null otherwise.</summary>
    public string? DeclineReason { get; private set; }

    /// <summary>The card gateway's reference for the charge when <see cref="TopUpStatus.Completed"/>.</summary>
    public string? CardReference { get; private set; }

    public DateTime CreatedOn { get; private set; }

    public DateTime UpdatedOn { get; private set; }

    /// <summary>How many times the charge was asked for again (<see cref="RequestChargeAgain"/>); 0 at first.</summary>
    public int ChargeResends { get; private set; }

    /// <summary>When the charge was last asked for again; null if never (then the last ask was at <see cref="CreatedOn"/>).</summary>
    public DateTime? ChargeResentOn { get; private set; }

    /// <summary>Completed or declined: later answers change nothing.</summary>
    public bool IsFinished => Status != TopUpStatus.Pending;

    /// <summary>
    /// Accepts a top-up of <paramref name="amount"/> to <paramref name="wallet"/> and asks the card gateway to charge it
    /// (<see cref="TopUpRequestedDomainEvent"/>). The wallet does not change until the charge is approved.
    /// </summary>
    /// <exception cref="DomainException">
    /// No id, a zero amount, more than <see cref="WalletAccount.MaxTopUp"/>, or the wallet is not active.
    /// </exception>
    public static TopUp Request(Guid topUpId, WalletAccount wallet, Money amount, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(wallet);
        ArgumentNullException.ThrowIfNull(amount);
        ArgumentNullException.ThrowIfNull(clock);
        if (topUpId == Guid.Empty)
        {
            throw new DomainException("A top-up needs an id.");
        }

        if (amount.IsZero)
        {
            throw new DomainException("A top-up must be more than zero.");
        }

        if (amount.IsGreaterThan(WalletAccount.MaxTopUp))
        {
            throw new DomainException($"A top-up cannot be more than {WalletAccount.MaxTopUp}.");
        }

        wallet.EnsureActive("be topped up");

        var now = clock.GetUtcNow().UtcDateTime;
        var topUp = new TopUp(topUpId, wallet, amount, now);
        topUp.AddDomainEvent(new TopUpRequestedDomainEvent(
            topUpId, wallet.Id, wallet.CustomerId, amount.MinorUnits, amount.Currency, now));
        return topUp;
    }

    /// <summary>
    /// The card gateway charged <paramref name="approved"/>: credits the wallet (<c>wallet.topped-up.v1</c>, whatever
    /// the wallet's status: the card was charged) and returns the ledger posting (wallet +, card gateway −) to append in
    /// the same unit of work. A completed top-up changes nothing (<see cref="Settlement.AlreadyDone"/>), a declined one
    /// neither (<see cref="Settlement.Contradicted"/>).
    /// </summary>
    /// <exception cref="DomainException">
    /// The wallet is not the top-up's, or the gateway approved another amount or currency than the top-up asked for (it
    /// charged something Wallet did not ask for: nothing is credited).
    /// </exception>
    public Settlement Complete(WalletAccount wallet, Money approved, string cardReference, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(wallet);
        ArgumentNullException.ThrowIfNull(approved);
        ArgumentNullException.ThrowIfNull(clock);
        if (FinishedAnswer(TopUpStatus.Completed) is { } answer)
        {
            return Settlement.Unchanged(answer);
        }

        if (wallet.Id != WalletId)
        {
            throw new DomainException("The wallet is not the top-up's.");
        }

        if (!approved.Equals(Amount))
        {
            throw new DomainException($"The card gateway approved {approved} for top-up {Id}, not the {Amount} asked for.");
        }

        var posting = wallet.TopUp(Id, Amount, clock);
        Status = TopUpStatus.Completed;
        CardReference = string.IsNullOrWhiteSpace(cardReference)
            ? null
            : ReasonCode.Normalize(cardReference, MaxReferenceLength);
        UpdatedOn = clock.GetUtcNow().UtcDateTime;
        BumpVersion();
        return Settlement.Posted(posting);
    }

    /// <summary>
    /// The card gateway declined the charge: nothing is credited (<see cref="TopUpDeclinedDomainEvent"/>). A declined
    /// top-up changes nothing (<see cref="TransitionOutcome.AlreadyDone"/>), a completed one neither
    /// (<see cref="TransitionOutcome.Contradicted"/>).
    /// </summary>
    public TransitionOutcome Decline(string reasonCode, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (FinishedAnswer(TopUpStatus.Declined) is { } answer)
        {
            return answer;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        Status = TopUpStatus.Declined;
        DeclineReason = ReasonCode.Normalize(reasonCode, MaxReasonLength);
        UpdatedOn = now;
        BumpVersion();
        AddDomainEvent(new TopUpDeclinedDomainEvent(
            Id, WalletId, CustomerId, Amount.MinorUnits, Amount.Currency, DeclineReason, now));
        return TransitionOutcome.Applied;
    }

    /// <summary>Whether the top-up is pending and its charge was last asked for at or before <paramref name="cutoff"/>.</summary>
    public bool IsChargeRequestDue(DateTime cutoff) => !IsFinished && (ChargeResentOn ?? CreatedOn) <= cutoff;

    /// <summary>
    /// The card gateway has not answered for <paramref name="resendAfter"/> since the charge was last asked for: asks
    /// again (<see cref="TopUpChargeRequestedAgainDomainEvent"/>, the same top-up id and amount), at most
    /// <paramref name="maxResends"/> times. Never fails the top-up: a charge may have happened.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="resendAfter"/> is not positive, or <paramref name="maxResends"/> is negative.</exception>
    public ChargeResendOutcome RequestChargeAgain(TimeSpan resendAfter, int maxResends, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(resendAfter, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfNegative(maxResends);
        if (IsFinished)
        {
            return ChargeResendOutcome.Finished;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        if (!IsChargeRequestDue(now - resendAfter))
        {
            return ChargeResendOutcome.NotDue;
        }

        if (ChargeResends >= maxResends)
        {
            return ChargeResendOutcome.LimitReached;
        }

        ChargeResends++;
        ChargeResentOn = now;
        BumpVersion();
        AddDomainEvent(new TopUpChargeRequestedAgainDomainEvent(
            Id, WalletId, CustomerId, Amount.MinorUnits, Amount.Currency, ChargeResends, now));
        return ChargeResendOutcome.Sent;
    }

    // Null while pending (the transition may run); otherwise how a finished top-up answers a request for `outcome`.
    private TransitionOutcome? FinishedAnswer(TopUpStatus outcome)
    {
        if (!IsFinished)
        {
            return null;
        }

        return Status == outcome ? TransitionOutcome.AlreadyDone : TransitionOutcome.Contradicted;
    }

    protected override Guid GenerateNewId() => Guid.NewGuid();
}

/// <summary>Port for <see cref="TopUp"/>.</summary>
public interface ITopUpRepository
{
    Task<TopUp?> GetAsync(Guid topUpId, CancellationToken cancellationToken);

    /// <summary>
    /// The ids of up to <paramref name="limit"/> pending top-ups whose charge was last asked for at or before
    /// <paramref name="cutoff"/> and asked for again fewer than <paramref name="maxResends"/> times, oldest ask first.
    /// </summary>
    Task<IReadOnlyList<Guid>> FindChargeRequestsDueAsync(
        DateTime cutoff, int maxResends, int limit, CancellationToken cancellationToken);

    void Add(TopUp topUp);
}
