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

/// <summary>
/// A top-up from a card (case 3), asynchronous: it is stored <c>Pending</c> with its charge request
/// (<see cref="TopUpRequestedDomainEvent"/>, sent to the card gateway in Partners through Kafka), and the gateway's
/// answer completes it (the wallet is credited) or declines it. Its id is the gateway's idempotency key, so the card is
/// charged at most once. A result for a finished top-up changes nothing.
/// </summary>
/// <remarks>
/// A pending top-up is never failed on a timeout: Wallet cannot know whether the gateway approved the charge (the answer
/// may still be on its way), and failing it would leave a charged card without a credit. A top-up pending too long is
/// reported instead (<c>wallet.topups.pending.stuck.count</c>, alert <c>TopUpsStuckPending</c>).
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

    /// <summary>Completed or declined: later answers are ignored.</summary>
    public bool IsFinished => Status != TopUpStatus.Pending;

    /// <summary>
    /// Accepts a top-up of <paramref name="amount"/> to <paramref name="wallet"/> and asks the card gateway to charge it
    /// (<see cref="TopUpRequestedDomainEvent"/>). The wallet does not change until the charge is approved.
    /// </summary>
    /// <exception cref="DomainException">No id, a zero amount, or more than <see cref="WalletAccount.MaxTopUp"/>.</exception>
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

        var now = clock.GetUtcNow().UtcDateTime;
        var topUp = new TopUp(topUpId, wallet, amount, now);
        topUp.AddDomainEvent(new TopUpRequestedDomainEvent(
            topUpId, wallet.Id, wallet.CustomerId, amount.MinorUnits, amount.Currency, now));
        return topUp;
    }

    /// <summary>
    /// The card was charged: credits the wallet (<c>wallet.topped-up.v1</c>) and returns the ledger posting (wallet +,
    /// card gateway −) to append in the same unit of work.
    /// </summary>
    /// <exception cref="DomainException">The top-up is finished, or the wallet is not its own.</exception>
    public Posting Complete(WalletAccount wallet, string cardReference, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        EnsurePending(wallet);

        var posting = wallet.TopUp(Id, Amount, clock);
        Status = TopUpStatus.Completed;
        CardReference = string.IsNullOrWhiteSpace(cardReference)
            ? null
            : ReasonCode.Normalize(cardReference, MaxReferenceLength);
        UpdatedOn = clock.GetUtcNow().UtcDateTime;
        return posting;
    }

    /// <summary>The card gateway declined the charge: nothing is credited (<see cref="TopUpDeclinedDomainEvent"/>).</summary>
    /// <exception cref="DomainException">The top-up is finished.</exception>
    public void Decline(string reasonCode, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        EnsureNotFinished();

        var now = clock.GetUtcNow().UtcDateTime;
        Status = TopUpStatus.Declined;
        DeclineReason = ReasonCode.Normalize(reasonCode, MaxReasonLength);
        UpdatedOn = now;
        AddDomainEvent(new TopUpDeclinedDomainEvent(
            Id, WalletId, CustomerId, Amount.MinorUnits, Amount.Currency, DeclineReason, now));
    }

    private void EnsurePending(WalletAccount wallet)
    {
        ArgumentNullException.ThrowIfNull(wallet);
        EnsureNotFinished();
        if (wallet.Id != WalletId)
        {
            throw new DomainException("The wallet is not the top-up's.");
        }
    }

    private void EnsureNotFinished()
    {
        if (IsFinished)
        {
            throw new DomainException($"The top-up is already {Status.ToString().ToLowerInvariant()}.");
        }
    }

    protected override Guid GenerateNewId() => Guid.NewGuid();
}

/// <summary>Port for <see cref="TopUp"/>.</summary>
public interface ITopUpRepository
{
    Task<TopUp?> GetAsync(Guid topUpId, CancellationToken cancellationToken);

    void Add(TopUp topUp);
}
