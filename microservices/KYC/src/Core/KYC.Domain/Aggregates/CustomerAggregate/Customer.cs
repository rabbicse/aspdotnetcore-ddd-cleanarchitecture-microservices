using KYC.Domain.Aggregates.CustomerAggregate.Events;
using KYC.Domain.SeedWork;
using KYC.Domain.ValueObjects;

namespace KYC.Domain.Aggregates.CustomerAggregate;

/// <summary>
/// Customer aggregate root. All invariants are enforced here, so an invalid
/// <see cref="Customer"/> can never be constructed or persisted. A customer is created with
/// <see cref="Register"/>, which also records the fact as a domain event.
/// </summary>
public sealed class Customer : AggregateRoot<Guid>
{
    /// <summary>Maximum length of <see cref="FirstName"/> and <see cref="LastName"/>.</summary>
    public const int MaxNameLength = 100;

    /// <summary>Earliest date of birth the domain accepts.</summary>
    public static readonly DateTime MinimumDateOfBirth = new(1900, 1, 1);

    /// <summary>Required by EF Core. Not usable from application code.</summary>
    private Customer()
    {
        FirstName = string.Empty;
        LastName = string.Empty;
        Address = Address.Empty;
    }

    private Customer(Guid id, string firstName, string lastName, DateTime dob, Address address) : base(id)
    {
        FirstName = firstName;
        LastName = lastName;
        Dob = dob;
        Address = address;
    }

    /// <summary>Gets the first name of the customer.</summary>
    public string FirstName { get; private set; }

    /// <summary>Gets the last name of the customer.</summary>
    public string LastName { get; private set; }

    /// <summary>Gets the date of birth of the customer.</summary>
    public DateTime Dob { get; private set; }

    /// <summary>Gets the address (value object) of the customer. Never null; empty when unknown.</summary>
    public Address Address { get; private set; }

    /// <summary>
    /// Registers a new customer with a newly generated id and raises <see cref="CustomerCreatedDomainEvent"/>.
    /// </summary>
    /// <param name="address">The address, or null when the customer supplied none.</param>
    /// <param name="clock">Source of "today" for the date of birth rule and of the event time.</param>
    /// <exception cref="ArgumentException">A name is empty or longer than <see cref="MaxNameLength"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The date of birth is in the future or before <see cref="MinimumDateOfBirth"/>.</exception>
    public static Customer Register(
        string firstName,
        string lastName,
        DateTime dob,
        Address? address,
        TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var now = clock.GetUtcNow().UtcDateTime;

        var customer = new Customer(
            Guid.NewGuid(),
            ValidateName(firstName, nameof(firstName)),
            ValidateName(lastName, nameof(lastName)),
            ValidateDateOfBirth(dob, now.Date),
            address ?? Address.Empty);

        customer.Raise(new CustomerCreatedDomainEvent(
            customer.Id, customer.FirstName, customer.LastName, customer.Dob, customer.Address, now));

        return customer;
    }

    /// <summary>Changes the customer's details and raises <see cref="CustomerUpdatedDomainEvent"/>.</summary>
    /// <remarks>A rejected update changes nothing and raises no event.</remarks>
    /// <exception cref="ArgumentException">A name is empty or longer than <see cref="MaxNameLength"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The date of birth is in the future or before <see cref="MinimumDateOfBirth"/>.</exception>
    public void Update(string firstName, string lastName, DateTime dob, Address? address, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var now = clock.GetUtcNow().UtcDateTime;

        // Validate everything before changing anything, so a rejected update leaves the customer untouched.
        var validFirstName = ValidateName(firstName, nameof(firstName));
        var validLastName = ValidateName(lastName, nameof(lastName));
        var validDob = ValidateDateOfBirth(dob, now.Date);

        FirstName = validFirstName;
        LastName = validLastName;
        Dob = validDob;
        Address = address ?? Address.Empty;

        Raise(new CustomerUpdatedDomainEvent(Id, FirstName, LastName, Dob, Address, now));
    }

    /// <summary>
    /// Records that the customer is being deleted and raises <see cref="CustomerDeletedDomainEvent"/> carrying
    /// the final state. The caller removes the aggregate through <see cref="ICustomerRepository.Remove"/>.
    /// </summary>
    public void Delete(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);

        Raise(new CustomerDeletedDomainEvent(
            Id, FirstName, LastName, Dob, Address, clock.GetUtcNow().UtcDateTime));
    }

    private static string ValidateName(string? value, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);

        var trimmed = value.Trim();
        if (trimmed.Length > MaxNameLength)
        {
            throw new ArgumentException($"Must not be longer than {MaxNameLength} characters.", parameterName);
        }

        return trimmed;
    }

    private static DateTime ValidateDateOfBirth(DateTime dob, DateTime today)
    {
        if (dob.Date > today)
        {
            throw new ArgumentOutOfRangeException(nameof(dob), dob, "Date of birth cannot be in the future.");
        }

        if (dob.Date < MinimumDateOfBirth)
        {
            throw new ArgumentOutOfRangeException(
                nameof(dob), dob, $"Date of birth cannot be before {MinimumDateOfBirth:yyyy-MM-dd}.");
        }

        return dob;
    }
}
