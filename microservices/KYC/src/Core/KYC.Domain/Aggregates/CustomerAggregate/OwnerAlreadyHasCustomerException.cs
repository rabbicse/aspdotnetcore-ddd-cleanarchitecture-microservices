using KYC.Domain.SeedWork;

namespace KYC.Domain.Aggregates.CustomerAggregate;

/// <summary>
/// The owner (a user's token <c>sub</c>) already has a customer that is not deleted: a user has at most one customer
/// record. Thrown by <see cref="IUnitOfWork.SaveChangesAsync"/> when the write store refuses a new customer for an
/// owner that has one (the store's unique index on the live owner), which is what happens when two registrations of
/// one user pass the <see cref="ICustomerRepository.ExistsForOwnerAsync"/> check at the same moment. Nothing of the
/// refused save is stored.
/// </summary>
public sealed class OwnerAlreadyHasCustomerException : DomainException
{
    public const string DefaultMessage = "The owner already has a customer that is not deleted.";

    public OwnerAlreadyHasCustomerException() : base(DefaultMessage)
    {
    }

    /// <param name="innerException">The store's unique-index violation that refused the save.</param>
    public OwnerAlreadyHasCustomerException(Exception? innerException) : base(DefaultMessage, innerException)
    {
    }
}
