using KYC.Domain.SeedWork;

namespace KYC.Domain.ValueObjects;

/// <summary>A person's name: a required first and last name, trimmed, each at most <see cref="MaxLength"/> characters.</summary>
public sealed class PersonName : ValueObject
{
    /// <summary>Maximum length of each part of the name.</summary>
    public const int MaxLength = 100;

    private PersonName(string firstName, string lastName)
    {
        FirstName = firstName;
        LastName = lastName;
    }

    public string FirstName { get; private set; }

    public string LastName { get; private set; }

    /// <summary>"First Last".</summary>
    public string FullName => $"{FirstName} {LastName}";

    /// <exception cref="DomainException">A part is blank or longer than <see cref="MaxLength"/>.</exception>
    public static PersonName Create(string? firstName, string? lastName) =>
        new(Validate(firstName, "First name"), Validate(lastName, "Last name"));

    /// <summary>A name that was validated when it was first recorded (rebuilt from a stored event).</summary>
    internal static PersonName Restore(string firstName, string lastName) => new(firstName, lastName);

    public override string ToString() => FullName;

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return FirstName;
        yield return LastName;
    }

    private static string Validate(string? value, string label)
    {
        var trimmed = value?.Trim() ?? string.Empty;

        if (trimmed.Length == 0)
        {
            throw new DomainException($"{label} is required.");
        }

        if (trimmed.Length > MaxLength)
        {
            throw new DomainException($"{label} must not be longer than {MaxLength} characters.");
        }

        return trimmed;
    }
}
