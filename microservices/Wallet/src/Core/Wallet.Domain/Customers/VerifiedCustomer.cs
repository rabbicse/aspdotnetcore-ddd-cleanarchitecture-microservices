using Wallet.Domain.SeedWork;

namespace Wallet.Domain.Customers;

/// <summary>
/// Wallet's local copy of a customer KYC has verified (from <c>kyc.customer-verified.v1</c>): only the id and when.
/// Only verified customers ever get a wallet; Wallet never asks KYC over HTTP.
/// </summary>
public sealed class VerifiedCustomer : AggregateRoot<Guid>
{
    /// <summary>For EF Core.</summary>
    private VerifiedCustomer() { }

    private VerifiedCustomer(Guid customerId, DateTime verifiedOn) : base(customerId) => VerifiedOn = verifiedOn;

    /// <summary>The customer's id in KYC (the aggregate's id).</summary>
    public Guid CustomerId => Id;

    public DateTime VerifiedOn { get; private set; }

    public static VerifiedCustomer Record(Guid customerId, DateTime verifiedOn)
    {
        if (customerId == Guid.Empty)
        {
            throw new DomainException("A customer id is required.");
        }

        return new VerifiedCustomer(customerId, verifiedOn);
    }

    protected override Guid GenerateNewId() => Guid.NewGuid();
}

/// <summary>Port for <see cref="VerifiedCustomer"/>.</summary>
public interface IVerifiedCustomerRepository
{
    Task<VerifiedCustomer?> FindAsync(Guid customerId, CancellationToken cancellationToken);

    void Add(VerifiedCustomer customer);
}
