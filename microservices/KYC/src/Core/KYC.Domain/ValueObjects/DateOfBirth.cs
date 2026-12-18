using KYC.Domain.SeedWork;

namespace KYC.Domain.ValueObjects;

/// <summary>
/// A date of birth: a calendar date (no time, no time zone) between <see cref="Minimum"/> and today.
/// </summary>
public sealed class DateOfBirth : ValueObject
{
    /// <summary>Earliest date of birth the domain accepts.</summary>
    public static readonly DateOnly Minimum = new(1900, 1, 1);

    private DateOfBirth(DateOnly value) => Value = value;

    public DateOnly Value { get; private set; }

    /// <param name="value">The date of birth.</param>
    /// <param name="clock">Decides what "today" is (UTC).</param>
    /// <exception cref="DomainException">The date is in the future or before <see cref="Minimum"/>.</exception>
    public static DateOfBirth Create(DateOnly value, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

        if (value > today)
        {
            throw new DomainException("Date of birth cannot be in the future.");
        }

        if (value < Minimum)
        {
            throw new DomainException($"Date of birth cannot be before {Minimum:yyyy-MM-dd}.");
        }

        return new DateOfBirth(value);
    }

    /// <summary>A date of birth that was validated when it was first recorded (rebuilt from a stored event).</summary>
    internal static DateOfBirth Restore(DateOnly value) => new(value);

    /// <summary>Age in whole years on <paramref name="onDate"/>.</summary>
    public int AgeOn(DateOnly onDate)
    {
        var age = onDate.Year - Value.Year;
        return Value.AddYears(age) > onDate ? age - 1 : age;
    }

    public override string ToString() => Value.ToString("yyyy-MM-dd");

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }
}
