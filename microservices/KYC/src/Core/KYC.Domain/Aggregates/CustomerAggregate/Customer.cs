using KYC.Domain.Aggregates.CustomerAggregate.Events;
using KYC.Domain.Enums;
using KYC.Domain.SeedWork;
using KYC.Domain.ValueObjects;

namespace KYC.Domain.Aggregates.CustomerAggregate;

/// <summary>
/// Customer aggregate root: a person going through KYC (know your customer) verification.
/// </summary>
/// <remarks>
/// <para>Lifecycle: <see cref="Register"/> creates a <see cref="KYCStatus.Pending"/> customer, which is then either
/// <see cref="Verify">verified</see> or <see cref="Reject">rejected</see>. Changing the details of a verified or
/// rejected customer sends it back to pending, because what was checked is no longer what is on file.
/// A <see cref="Delete">deleted</see> customer accepts no further changes.</para>
/// <para>Every state change raises a domain event. Value objects (<see cref="PersonName"/>, <see cref="DateOfBirth"/>,
/// <see cref="ValueObjects.Address"/>) validate themselves, so the aggregate only guards its own rules.</para>
/// </remarks>
public sealed class Customer : AggregateRoot<Guid>
{
    /// <summary>Maximum length of <see cref="RejectionReason"/>.</summary>
    public const int MaxRejectionReasonLength = 500;

    /// <summary>Required by EF Core. Not usable from application code.</summary>
    private Customer()
    {
        Name = null!;
        DateOfBirth = null!;
        Address = Address.Empty;
    }

    private Customer(Guid id, PersonName name, DateOfBirth dateOfBirth, Address address) : base(id)
    {
        Name = name;
        DateOfBirth = dateOfBirth;
        Address = address;
        Status = KYCStatus.Pending;
    }

    public PersonName Name { get; private set; }

    public DateOfBirth DateOfBirth { get; private set; }

    /// <summary>Never null; <see cref="Address.Empty"/> when unknown.</summary>
    public Address Address { get; private set; }

    public KYCStatus Status { get; private set; }

    /// <summary>Why verification failed. Only set while <see cref="Status"/> is <see cref="KYCStatus.Rejected"/>.</summary>
    public string? RejectionReason { get; private set; }

    public bool IsDeleted { get; private set; }

    /// <summary>Registers a new, pending customer and raises <see cref="CustomerCreatedDomainEvent"/>.</summary>
    /// <param name="address">The address, or null when the customer supplied none.</param>
    /// <param name="clock">Stamps the event.</param>
    public static Customer Register(PersonName name, DateOfBirth dateOfBirth, Address? address, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(dateOfBirth);
        ArgumentNullException.ThrowIfNull(clock);

        var customer = new Customer(Guid.NewGuid(), name, dateOfBirth, address ?? Address.Empty);
        customer.Raise(new CustomerCreatedDomainEvent(customer, Now(clock)));

        return customer;
    }

    /// <summary>
    /// Replaces the customer's details and raises <see cref="CustomerUpdatedDomainEvent"/>. A verified or rejected
    /// customer goes back to <see cref="KYCStatus.Pending"/>. Supplying the current details changes nothing and raises no event.
    /// </summary>
    /// <exception cref="DomainException">The customer is deleted.</exception>
    public void UpdateDetails(PersonName name, DateOfBirth dateOfBirth, Address? address, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(dateOfBirth);
        ArgumentNullException.ThrowIfNull(clock);
        EnsureNotDeleted();

        address ??= Address.Empty;
        if (Name == name && DateOfBirth == dateOfBirth && Address == address)
        {
            return;
        }

        Name = name;
        DateOfBirth = dateOfBirth;
        Address = address;
        Status = KYCStatus.Pending;
        RejectionReason = null;

        Raise(new CustomerUpdatedDomainEvent(this, Now(clock)));
    }

    /// <summary>Marks a pending customer as verified and raises <see cref="CustomerVerifiedDomainEvent"/>.</summary>
    /// <exception cref="DomainException">The customer is deleted or not pending.</exception>
    public void Verify(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        EnsureNotDeleted();
        EnsurePending("verified");

        Status = KYCStatus.Verified;

        Raise(new CustomerVerifiedDomainEvent(Id, Now(clock)));
    }

    /// <summary>Marks a pending customer as rejected and raises <see cref="CustomerRejectedDomainEvent"/>.</summary>
    /// <param name="reason">Why verification failed. Required, at most <see cref="MaxRejectionReasonLength"/> characters.</param>
    /// <exception cref="DomainException">The reason is invalid, or the customer is deleted or not pending.</exception>
    public void Reject(string reason, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        EnsureNotDeleted();
        EnsurePending("rejected");

        var trimmed = reason?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            throw new DomainException("A rejection needs a reason.");
        }

        if (trimmed.Length > MaxRejectionReasonLength)
        {
            throw new DomainException($"The rejection reason must not be longer than {MaxRejectionReasonLength} characters.");
        }

        Status = KYCStatus.Rejected;
        RejectionReason = trimmed;

        Raise(new CustomerRejectedDomainEvent(Id, trimmed, Now(clock)));
    }

    /// <summary>Deletes the customer (soft delete) and raises <see cref="CustomerDeletedDomainEvent"/>.</summary>
    /// <exception cref="DomainException">The customer is already deleted.</exception>
    public void Delete(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        EnsureNotDeleted();

        IsDeleted = true;

        Raise(new CustomerDeletedDomainEvent(this, Now(clock)));
    }

    private void EnsureNotDeleted()
    {
        if (IsDeleted)
        {
            throw new DomainException("The customer has been deleted.");
        }
    }

    private void EnsurePending(string outcome)
    {
        if (Status != KYCStatus.Pending)
        {
            throw new DomainException(
                $"Only a pending customer can be {outcome}; this customer is {Status.ToString().ToLowerInvariant()}.");
        }
    }

    private static DateTime Now(TimeProvider clock) => clock.GetUtcNow().UtcDateTime;
}
