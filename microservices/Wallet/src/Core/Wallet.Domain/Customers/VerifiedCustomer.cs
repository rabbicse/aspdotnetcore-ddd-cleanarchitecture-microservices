using Wallet.Domain.SeedWork;

namespace Wallet.Domain.Customers;

/// <summary>
/// Wallet's local copy of a customer KYC has verified (from <c>kyc.customer-verified.v1</c>): the id, when, and the
/// owner (the Chabi subject that registered the customer, null when KYC ran with auth off). Only verified customers
/// ever get a wallet; Wallet never asks KYC over HTTP. What KYC says later (details changed, rejected, deleted) is
/// applied to the customer's wallet (<see cref="Wallets.WalletAccount.Suspend"/>, <c>Close</c>), not here.
/// </summary>
public sealed class VerifiedCustomer : AggregateRoot<Guid>
{
    /// <summary>For EF Core.</summary>
    private VerifiedCustomer() { }

    private VerifiedCustomer(Guid customerId, DateTime verifiedOn, string? ownerId) : base(customerId)
    {
        VerifiedOn = verifiedOn;
        OwnerId = ownerId;
    }

    /// <summary>The customer's id in KYC (the aggregate's id).</summary>
    public Guid CustomerId => Id;

    public DateTime VerifiedOn { get; private set; }

    /// <summary>The user who owns the customer (a token's <c>sub</c>), or null when it has no owner.</summary>
    public string? OwnerId { get; private set; }

    /// <exception cref="DomainException">The customer id is empty, or the owner id is blank or too long.</exception>
    public static VerifiedCustomer Record(Guid customerId, DateTime verifiedOn, string? ownerId = null)
    {
        if (customerId == Guid.Empty)
        {
            throw new DomainException("A customer id is required.");
        }

        return new VerifiedCustomer(customerId, verifiedOn, Owner.Validate(ownerId));
    }

    protected override Guid GenerateNewId() => Guid.NewGuid();
}

/// <summary>Port for <see cref="VerifiedCustomer"/>.</summary>
public interface IVerifiedCustomerRepository
{
    Task<VerifiedCustomer?> FindAsync(Guid customerId, CancellationToken cancellationToken);

    void Add(VerifiedCustomer customer);
}
