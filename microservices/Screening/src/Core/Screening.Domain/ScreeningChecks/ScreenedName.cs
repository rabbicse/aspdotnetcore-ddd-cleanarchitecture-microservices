using System.Globalization;
using System.Text;
using Mehedi.Core.SharedKernel;
using Screening.Domain.SeedWork;

namespace Screening.Domain.ScreeningChecks;

/// <summary>
/// A person's full name in the normalised form the sanctions list is matched against: lower case, accents removed,
/// every character that is not a letter or a digit treated as a space, runs of spaces collapsed. "  José   O'Brien-Smith "
/// becomes "jose o brien smith".
/// </summary>
/// <remarks>
/// Personal data: Screening keeps it on the customer's <see cref="ScreeningCheck"/> only (see the retention policy in
/// the service README), never logs it and never publishes it. <see cref="ToString"/> deliberately does not return it.
/// </remarks>
public sealed class ScreenedName : ValueObject
{
    /// <summary>The longest normalised name accepted (KYC allows 100 characters for each part).</summary>
    public const int MaxLength = 250;

    private ScreenedName(string value)
    {
        Value = value;
        Tokens = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>The normalised full name.</summary>
    public string Value { get; }

    /// <summary>The words of the normalised name, in order.</summary>
    public IReadOnlyList<string> Tokens { get; }

    /// <summary>Normalises a first and last name into one full name.</summary>
    /// <exception cref="DomainException">Nothing that could be screened is left after normalising.</exception>
    public static ScreenedName From(string? firstName, string? lastName) => Parse($"{firstName} {lastName}");

    /// <summary>Normalises a full name (also used for the entries of the sanctions list).</summary>
    /// <exception cref="DomainException">Nothing that could be screened is left after normalising.</exception>
    public static ScreenedName Parse(string? fullName)
    {
        var normalised = Normalise(fullName ?? string.Empty);
        if (normalised.Length == 0)
        {
            throw new DomainException("A name to screen needs at least one letter or digit.");
        }

        if (normalised.Length > MaxLength)
        {
            throw new DomainException($"A name to screen may have at most {MaxLength} characters.");
        }

        return new ScreenedName(normalised);
    }

    /// <summary>The normalised form of <paramref name="text"/>; empty if it has no letters or digits.</summary>
    public static string Normalise(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        // FormD splits "é" into "e" + a combining accent, which is then dropped.
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        var pendingSpace = false;

        foreach (var character in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(character);
            if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)
            {
                continue;
            }

            if (char.IsLetterOrDigit(character))
            {
                if (pendingSpace && builder.Length > 0)
                {
                    builder.Append(' ');
                }

                builder.Append(char.ToLowerInvariant(character));
                pendingSpace = false;
            }
            else
            {
                pendingSpace = true;
            }
        }

        return builder.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>Never the name itself: a name must not end up in a log line by accident.</summary>
    public override string ToString() => $"ScreenedName({Tokens.Count} words)";

    protected override IEnumerable<object> GetEqualityComponents()
    {
        yield return Value;
    }
}
