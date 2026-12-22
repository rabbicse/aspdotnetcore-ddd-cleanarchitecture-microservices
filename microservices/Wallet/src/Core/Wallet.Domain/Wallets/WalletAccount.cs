using Wallet.Domain.Ledger;
using Wallet.Domain.SeedWork;

namespace Wallet.Domain.Wallets;

/// <summary>Where a wallet stands in its customer's KYC lifecycle.</summary>
public enum WalletStatus
{
    /// <summary>The customer is verified: money may come in and go out.</summary>
    Active,

    /// <summary>
    /// KYC sent the customer back to Pending (details changed) or rejected them: no new top-up, transfer out,
    /// withdrawal or transfer in. Sagas already in flight finish normally. The next verification reactivates it.
    /// </summary>
    Suspended,

    /// <summary>The customer was deleted in KYC. Terminal: the wallet never takes a new money movement again.</summary>
    Closed,
}

/// <summary>
/// A customer's wallet (the design's <c>Wallet</c>; named <c>WalletAccount</c> because <c>Wallet</c> is the service's
/// root namespace). One per verified customer, in BDT.
/// </summary>
/// <remarks>
/// <para><see cref="Balance"/> is the money in the wallet; <see cref="AvailableBalance"/> is the balance minus the open
/// holds. Invariant: the available balance never goes below zero.</para>
/// <para><c>Version</c> (from <see cref="AggregateRoot{TId}"/>) goes up by one on every change and is the
/// optimistic-concurrency token (<c>wallets.version</c>): two requests that change the same wallet at once cannot both
/// commit.</para>
/// <para>Lifecycle, from KYC's customer events: <see cref="WalletStatus.Active"/> ⇄ <see cref="WalletStatus.Suspended"/>
/// → <see cref="WalletStatus.Closed"/>. Only an active wallet starts a money movement (a top-up, a hold for a transfer
/// out or a withdrawal) or receives a new transfer. What a saga already accepted always settles: an approved top-up is
/// credited, a cleared transfer reaches its recipient, a hold is captured or released, whatever the status is by then.
/// Closing keeps the balance and the ledger: the money stays visible to operators.</para>
/// </remarks>
public sealed class WalletAccount : AggregateRoot<Guid>
{
    /// <summary>The largest single top-up: 1,000,000 BDT.</summary>
    public static readonly Money MaxTopUp = Money.Of(100_000_000);

    /// <summary>The longest status reason kept.</summary>
    public const int MaxStatusReasonLength = 100;

    /// <summary>Suspended: KYC sent the customer back to Pending (<c>kyc.customer-updated.v1</c>).</summary>
    public const string KycPendingReason = "kyc-pending";

    /// <summary>Suspended: KYC rejected the customer (<c>kyc.customer-rejected.v1</c>).</summary>
    public const string KycRejectedReason = "kyc-rejected";

    /// <summary>Closed: KYC deleted the customer (<c>kyc.customer-deleted.v1</c>).</summary>
    public const string CustomerDeletedReason = "customer-deleted";

    private readonly List<Hold> _holds = [];

    /// <summary>For EF Core.</summary>
    private WalletAccount() { }

    private WalletAccount(Guid id, Guid customerId, string? ownerId, DateTime openedOn) : base(id)
    {
        CustomerId = customerId;
        OwnerId = ownerId;
        Balance = Money.Zero;
        Status = WalletStatus.Active;
        OpenedOn = openedOn;
    }

    public Guid CustomerId { get; private set; }

    /// <summary>
    /// The user who may use the wallet: the Chabi subject (<c>sub</c>) that registered the customer in KYC, or null
    /// when the customer has no owner (registered with auth off). An unowned wallet is for operators only.
    /// </summary>
    public string? OwnerId { get; private set; }

    public Money Balance { get; private set; } = Money.Zero;

    public string Currency => Balance.Currency;

    /// <summary>Balance minus the open holds.</summary>
    public Money AvailableBalance =>
        Balance.Subtract(Money.Of(_holds.Where(hold => hold.IsOpen).Sum(hold => hold.Amount.MinorUnits)));

    public IReadOnlyCollection<Hold> Holds => _holds.AsReadOnly();

    public DateTime OpenedOn { get; private set; }

    public WalletStatus Status { get; private set; }

    /// <summary>Why the wallet is suspended or closed (<see cref="KycPendingReason"/>, ...); null while active.</summary>
    public string? StatusReason { get; private set; }

    /// <summary>When the status last changed; null while it never did (active since it opened).</summary>
    public DateTime? StatusChangedOn { get; private set; }

    /// <summary>
    /// When the newest KYC fact this wallet's status follows happened (its event's occurred-on: the verification that
    /// opened or reactivated it, the update or rejection that suspended it, the deletion that closed it). A lifecycle
    /// fact older than this is <see cref="TransitionOutcome.Outdated"/>, so a replayed dead letter cannot undo a newer
    /// one. Null for a wallet opened before it was recorded: then the next fact is taken as it comes.
    /// </summary>
    public DateTime? StatusAsOf { get; private set; }

    /// <summary>Whether a money movement may start: the customer is verified.</summary>
    public bool IsActive => Status == WalletStatus.Active;

    /// <summary>Whether <paramref name="userId"/> (a token's <c>sub</c>) owns this wallet. Never true for a null id or an unowned wallet.</summary>
    public bool IsOwnedBy(string? userId) => Owner.Matches(OwnerId, userId);

    /// <summary>Opens a wallet with a zero balance for a verified customer. Raises <see cref="WalletOpenedDomainEvent"/>.</summary>
    /// <param name="walletId">The new wallet's id.</param>
    /// <param name="customerId">The verified customer.</param>
    /// <param name="clock">Stamps the opening.</param>
    /// <param name="ownerId">The customer's owner (a token's <c>sub</c>), or null; at most <see cref="Owner.MaxLength"/> characters.</param>
    /// <exception cref="DomainException">An id is empty, or the owner id is blank or too long.</exception>
    /// <param name="verifiedOn">When KYC verified the customer (<see cref="StatusAsOf"/>), if known.</param>
    public static WalletAccount Open(
        Guid walletId, Guid customerId, TimeProvider clock, string? ownerId = null, DateTime? verifiedOn = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (walletId == Guid.Empty || customerId == Guid.Empty)
        {
            throw new DomainException("A wallet needs an id and a customer.");
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var wallet = new WalletAccount(walletId, customerId, Owner.Validate(ownerId), now) { StatusAsOf = verifiedOn };
        wallet.AddDomainEvent(new WalletOpenedDomainEvent(walletId, customerId, wallet.Currency, now));
        return wallet;
    }

    /// <summary>
    /// KYC no longer vouches for the customer (details changed, or rejected): new money movements are refused until the
    /// next verification. Raises <see cref="WalletSuspendedDomainEvent"/>. Suspended for the same reason again changes
    /// nothing; a new reason is recorded (another event). A closed wallet stays closed
    /// (<see cref="TransitionOutcome.Contradicted"/>).
    /// </summary>
    /// <exception cref="DomainException">The reason is blank or longer than <see cref="MaxStatusReasonLength"/>.</exception>
    /// <param name="asOf">When KYC's fact happened (the event's occurred-on); the clock's now when not given.</param>
    public TransitionOutcome Suspend(string reasonCode, TimeProvider clock, DateTime? asOf = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (string.IsNullOrWhiteSpace(reasonCode) || reasonCode.Trim().Length > MaxStatusReasonLength)
        {
            throw new DomainException($"A suspension needs a reason of 1 to {MaxStatusReasonLength} characters.");
        }

        var reason = reasonCode.Trim();
        var now = clock.GetUtcNow().UtcDateTime;
        var factOn = asOf ?? now;
        if (Status == WalletStatus.Closed)
        {
            return TransitionOutcome.Contradicted;
        }

        if (IsOutdated(factOn))
        {
            return TransitionOutcome.Outdated;
        }

        if (Status == WalletStatus.Suspended && string.Equals(StatusReason, reason, StringComparison.Ordinal))
        {
            Follow(factOn);
            return TransitionOutcome.AlreadyDone;
        }

        ChangeStatus(WalletStatus.Suspended, reason, now, factOn);
        AddDomainEvent(new WalletSuspendedDomainEvent(Id, CustomerId, reason, now));
        return TransitionOutcome.Applied;
    }

    /// <summary>
    /// KYC verified the customer again: a suspended wallet is active again (<see cref="WalletReactivatedDomainEvent"/>).
    /// An active wallet changes nothing; a closed one stays closed (<see cref="TransitionOutcome.Contradicted"/>).
    /// </summary>
    /// <param name="asOf">When KYC verified the customer (the event's occurred-on); the clock's now when not given.</param>
    public TransitionOutcome Reactivate(TimeProvider clock, DateTime? asOf = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var now = clock.GetUtcNow().UtcDateTime;
        var factOn = asOf ?? now;
        if (Status == WalletStatus.Closed)
        {
            return TransitionOutcome.Contradicted;
        }

        if (IsOutdated(factOn))
        {
            return TransitionOutcome.Outdated;
        }

        if (Status == WalletStatus.Active)
        {
            Follow(factOn);
            return TransitionOutcome.AlreadyDone;
        }

        ChangeStatus(WalletStatus.Active, null, now, factOn);
        AddDomainEvent(new WalletReactivatedDomainEvent(Id, CustomerId, now));
        return TransitionOutcome.Applied;
    }

    /// <summary>
    /// KYC deleted the customer: the wallet closes for good (<see cref="WalletClosedDomainEvent"/>). Its balance and
    /// ledger stay; holds already placed are still captured or released by their sagas. Closing a closed wallet changes
    /// nothing.
    /// </summary>
    /// <param name="asOf">When KYC deleted the customer (the event's occurred-on); the clock's now when not given. A
    /// deletion is final in KYC, so it closes the wallet whenever it happened.</param>
    public TransitionOutcome Close(TimeProvider clock, DateTime? asOf = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (Status == WalletStatus.Closed)
        {
            return TransitionOutcome.AlreadyDone;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var factOn = asOf ?? now;
        ChangeStatus(WalletStatus.Closed, CustomerDeletedReason, now, StatusAsOf is { } seen && seen > factOn ? seen : factOn);
        AddDomainEvent(new WalletClosedDomainEvent(Id, CustomerId, Balance.MinorUnits, now));
        return TransitionOutcome.Applied;
    }

    /// <summary>
    /// Credits a top-up the card gateway approved; only <c>TopUp.Complete</c> calls it. Returns the ledger posting
    /// (wallet credited, card gateway debited) to append in the same unit of work. Raises
    /// <see cref="WalletToppedUpDomainEvent"/>. Whatever the status: the card was charged, so the money is the customer's.
    /// </summary>
    /// <exception cref="DomainException">The amount is zero or above <see cref="MaxTopUp"/>.</exception>
    internal Posting TopUp(Guid topUpId, Money amount, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(amount);
        ArgumentNullException.ThrowIfNull(clock);
        if (amount.IsZero)
        {
            throw new DomainException("A top-up must be more than zero.");
        }

        if (amount.IsGreaterThan(MaxTopUp))
        {
            throw new DomainException($"A top-up cannot be more than {MaxTopUp}.");
        }

        var now = clock.GetUtcNow().UtcDateTime;
        Credit(amount);
        AddDomainEvent(new WalletToppedUpDomainEvent(Id, CustomerId, topUpId, amount.MinorUnits, Currency, Balance.MinorUnits, now));
        return Posting.TopUp(topUpId, Id, amount, now);
    }

    /// <summary>
    /// The money of a cleared transfer arrives; only <c>Transfer.Complete</c> (one transaction) and
    /// <c>TransferReceipt.Credit</c> (the credit leg) call it, after checking the wallet is active, and book the
    /// posting. Raises <see cref="TransferReceivedDomainEvent"/>.
    /// </summary>
    /// <exception cref="DomainException">The amount is zero.</exception>
    internal void ReceiveTransfer(Guid transferId, Money amount, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(amount);
        ArgumentNullException.ThrowIfNull(clock);
        if (amount.IsZero)
        {
            throw new DomainException("A transfer must be more than zero.");
        }

        var now = clock.GetUtcNow().UtcDateTime;
        Credit(amount);
        AddDomainEvent(new TransferReceivedDomainEvent(
            Id, CustomerId, transferId, amount.MinorUnits, Currency, Balance.MinorUnits, now));
    }

    /// <summary>
    /// The money of a transfer whose credit was refused comes back (the debit leg reversed); only
    /// <c>Transfer.Refund</c> calls it and books the posting. Whatever the status: it is the customer's own money.
    /// Raises <see cref="TransferRefundedDomainEvent"/>.
    /// </summary>
    /// <exception cref="DomainException">The amount is zero.</exception>
    internal void ReceiveRefund(Guid transferId, Money amount, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(amount);
        ArgumentNullException.ThrowIfNull(clock);
        if (amount.IsZero)
        {
            throw new DomainException("A refund must be more than zero.");
        }

        var now = clock.GetUtcNow().UtcDateTime;
        Credit(amount);
        AddDomainEvent(new TransferRefundedDomainEvent(Id, CustomerId, transferId, amount.MinorUnits, Currency, Balance.MinorUnits, now));
    }

    /// <summary>
    /// Reserves money for a saga (transfer or withdrawal): the available balance drops, the balance does not.
    /// </summary>
    /// <exception cref="DomainException">The wallet is not active, a zero amount, or not enough available balance.</exception>
    public Hold PlaceHold(Guid holdId, Money amount, HoldReason reason, Guid reasonId, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(amount);
        ArgumentNullException.ThrowIfNull(clock);
        EnsureActive("move money out");
        if (amount.IsZero)
        {
            throw new DomainException("A hold must be more than zero.");
        }

        if (amount.IsGreaterThan(AvailableBalance))
        {
            throw new DomainException("Not enough available balance.");
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var hold = new Hold(holdId, Id, amount, reason, reasonId, now);
        _holds.Add(hold);
        BumpVersion();
        AddDomainEvent(new HoldPlacedDomainEvent(Id, holdId, amount.MinorUnits, reason, reasonId, now));
        return hold;
    }

    /// <summary>The held money leaves the wallet: the hold closes and the balance is debited by its amount.</summary>
    /// <exception cref="DomainException">Unknown hold, or it is not open.</exception>
    public Money CaptureHold(Guid holdId, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var hold = FindHold(holdId);
        var now = clock.GetUtcNow().UtcDateTime;
        hold.Capture(now);
        Balance = Balance.Subtract(hold.Amount);
        BumpVersion();
        AddDomainEvent(new HoldCapturedDomainEvent(Id, holdId, hold.Amount.MinorUnits, now));
        return hold.Amount;
    }

    /// <summary>Compensation: the hold closes and its money is available again. The balance does not change.</summary>
    /// <exception cref="DomainException">Unknown hold, or it is not open.</exception>
    public void ReleaseHold(Guid holdId, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var hold = FindHold(holdId);
        var now = clock.GetUtcNow().UtcDateTime;
        hold.Release(now);
        BumpVersion();
        AddDomainEvent(new HoldReleasedDomainEvent(Id, holdId, hold.Amount.MinorUnits, now));
    }

    /// <summary>Refuses a new money movement on a wallet that is not active.</summary>
    /// <param name="action">What was asked, for the message ("be topped up", "move money out").</param>
    /// <exception cref="DomainException">The wallet is suspended or closed.</exception>
    internal void EnsureActive(string action)
    {
        if (!IsActive)
        {
            throw new DomainException($"The wallet is {Status.ToString().ToLowerInvariant()}: it cannot {action}.");
        }
    }

    // Adds money to the balance; the caller raises the event and books the matching ledger posting.
    private void Credit(Money amount)
    {
        Balance = Balance.Add(amount);
        BumpVersion();
    }

    private bool IsOutdated(DateTime factOn) => StatusAsOf is { } seen && factOn < seen;

    // The same status, confirmed by a newer fact: remember the fact's time (no event, the status did not change).
    private void Follow(DateTime factOn)
    {
        if (StatusAsOf is { } seen && factOn <= seen)
        {
            return;
        }

        StatusAsOf = factOn;
        BumpVersion();
    }

    private void ChangeStatus(WalletStatus status, string? reason, DateTime now, DateTime factOn)
    {
        Status = status;
        StatusReason = reason;
        StatusChangedOn = now;
        StatusAsOf = factOn;
        BumpVersion();
    }

    private Hold FindHold(Guid holdId) =>
        _holds.SingleOrDefault(hold => hold.Id == holdId) ?? throw new DomainException("The hold does not exist.");

    protected override Guid GenerateNewId() => Guid.NewGuid();
}

/// <summary>Port for <see cref="WalletAccount"/>; holds are always loaded with their wallet.</summary>
public interface IWalletRepository
{
    Task<WalletAccount?> GetAsync(Guid walletId, CancellationToken cancellationToken);

    /// <summary>The customer's wallet, whatever its status (one per customer).</summary>
    Task<WalletAccount?> GetByCustomerIdAsync(Guid customerId, CancellationToken cancellationToken);

    void Add(WalletAccount wallet);

    /// <summary>
    /// The unit of work's save checks that <paramref name="wallet"/> still has the version it was loaded with, without
    /// changing it: a request that relied on its status (a transfer's recipient, a top-up's wallet) then fails with a
    /// concurrency conflict if a suspension or closure committed meanwhile. Concurrent requests that only read it do
    /// not conflict with each other.
    /// </summary>
    void ConfirmUnchanged(WalletAccount wallet);
}
