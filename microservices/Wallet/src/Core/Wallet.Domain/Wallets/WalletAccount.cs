using Wallet.Domain.Ledger;
using Wallet.Domain.SeedWork;

namespace Wallet.Domain.Wallets;

/// <summary>
/// A customer's wallet (the design's <c>Wallet</c>; named <c>WalletAccount</c> because <c>Wallet</c> is the service's
/// root namespace). One per verified customer, in BDT.
/// </summary>
/// <remarks>
/// <para><see cref="Balance"/> is the money in the wallet; <see cref="AvailableBalance"/> is the balance minus the open
/// holds. Invariant: the available balance never goes below zero.</para>
/// <para><see cref="Version"/> goes up by one on every change and is the optimistic-concurrency token
/// (<c>wallets.version</c>): two requests that change the same wallet at once cannot both commit.</para>
/// </remarks>
public sealed class WalletAccount : AggregateRoot<Guid>
{
    /// <summary>The largest single top-up: 1,000,000 BDT.</summary>
    public static readonly Money MaxTopUp = Money.Of(100_000_000);

    private readonly List<Hold> _holds = [];

    /// <summary>For EF Core.</summary>
    private WalletAccount() { }

    private WalletAccount(Guid id, Guid customerId, string? ownerId, DateTime openedOn) : base(id)
    {
        CustomerId = customerId;
        OwnerId = ownerId;
        Balance = Money.Zero;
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

    /// <summary>Optimistic-concurrency token; +1 on every change.</summary>
    public int Version { get; private set; }

    /// <summary>Whether <paramref name="userId"/> (a token's <c>sub</c>) owns this wallet. Never true for a null id or an unowned wallet.</summary>
    public bool IsOwnedBy(string? userId) => Owner.Matches(OwnerId, userId);

    /// <summary>Opens a wallet with a zero balance for a verified customer. Raises <see cref="WalletOpenedDomainEvent"/>.</summary>
    /// <param name="walletId">The new wallet's id.</param>
    /// <param name="customerId">The verified customer.</param>
    /// <param name="clock">Stamps the opening.</param>
    /// <param name="ownerId">The customer's owner (a token's <c>sub</c>), or null; at most <see cref="Owner.MaxLength"/> characters.</param>
    /// <exception cref="DomainException">An id is empty, or the owner id is blank or too long.</exception>
    public static WalletAccount Open(Guid walletId, Guid customerId, TimeProvider clock, string? ownerId = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (walletId == Guid.Empty || customerId == Guid.Empty)
        {
            throw new DomainException("A wallet needs an id and a customer.");
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var wallet = new WalletAccount(walletId, customerId, Owner.Validate(ownerId), now);
        wallet.AddDomainEvent(new WalletOpenedDomainEvent(walletId, customerId, wallet.Currency, now));
        return wallet;
    }

    /// <summary>
    /// Credits a top-up the card gateway approved. Returns the ledger posting (wallet credited, card gateway debited)
    /// to append in the same unit of work. Raises <see cref="WalletToppedUpDomainEvent"/>.
    /// </summary>
    /// <exception cref="DomainException">The amount is zero or above <see cref="MaxTopUp"/>.</exception>
    public Posting TopUp(Guid topUpId, Money amount, TimeProvider clock)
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

    /// <summary>Adds money to the balance. Callers book the matching ledger posting.</summary>
    public void Credit(Money amount)
    {
        ArgumentNullException.ThrowIfNull(amount);
        Balance = Balance.Add(amount);
        Version++;
    }

    /// <summary>
    /// Reserves money for a saga (transfer or withdrawal): the available balance drops, the balance does not.
    /// </summary>
    /// <exception cref="DomainException">Zero amount, or not enough available balance.</exception>
    public Hold PlaceHold(Guid holdId, Money amount, HoldReason reason, Guid reasonId, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(amount);
        ArgumentNullException.ThrowIfNull(clock);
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
        Version++;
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
        Version++;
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
        Version++;
        AddDomainEvent(new HoldReleasedDomainEvent(Id, holdId, hold.Amount.MinorUnits, now));
    }

    private Hold FindHold(Guid holdId) =>
        _holds.SingleOrDefault(hold => hold.Id == holdId) ?? throw new DomainException("The hold does not exist.");

    protected override Guid GenerateNewId() => Guid.NewGuid();
}

/// <summary>Port for <see cref="WalletAccount"/>; holds are always loaded with their wallet.</summary>
public interface IWalletRepository
{
    Task<WalletAccount?> GetAsync(Guid walletId, CancellationToken cancellationToken);

    Task<WalletAccount?> GetByCustomerIdAsync(Guid customerId, CancellationToken cancellationToken);

    /// <summary>The wallet owned by <paramref name="ownerId"/> (the oldest, should a user own more than one), or null.</summary>
    Task<WalletAccount?> GetByOwnerAsync(string ownerId, CancellationToken cancellationToken);

    void Add(WalletAccount wallet);
}
