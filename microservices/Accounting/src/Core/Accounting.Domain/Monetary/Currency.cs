using Accounting.Domain.SeedWork;

namespace Accounting.Domain.Monetary;

/// <summary>An ISO 4217 currency code: three upper-case letters (<c>BDT</c> today). Stored as its code.</summary>
public sealed record Currency
{
    private Currency(string code) => Code = code;

    /// <summary>The three-letter code, upper case.</summary>
    public string Code { get; }

    /// <exception cref="DomainException"><paramref name="code"/> is not three upper-case ASCII letters.</exception>
    public static Currency Create(string? code)
    {
        if (code is not { Length: 3 } || !code.All(char.IsAsciiLetterUpper))
        {
            throw new DomainException($"'{code}' is not an ISO 4217 currency code.");
        }

        return new Currency(code);
    }

    /// <summary>Rebuilds a code that was validated before it was stored (the EF value converter).</summary>
    internal static Currency Restore(string code) => new(code);

    public override string ToString() => Code;
}
