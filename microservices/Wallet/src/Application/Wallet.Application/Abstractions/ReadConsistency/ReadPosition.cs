using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace Wallet.Application.Abstractions.ReadConsistency;

/// <summary>
/// A position in the primary's write-ahead log, after a write committed: the <c>X-Read-After</c> token a write answers
/// with and a later read sends back. It is a PostgreSQL LSN (<c>16/B374D848</c>: two hex numbers of up to 8 digits),
/// and nothing else is accepted, because it is written into <c>WAIT FOR LSN '...'</c> as a literal (WAIT takes no bind
/// parameters).
/// </summary>
public sealed partial record ReadPosition
{
    private ReadPosition(string value) => Value = value;

    /// <summary>The LSN as PostgreSQL prints it.</summary>
    public string Value { get; }

    /// <summary>
    /// <paramref name="text"/> as a position, if it is exactly <c>hex/hex</c> (1 to 8 hex digits each side, nothing
    /// around it: no spaces, quotes, newline or second value).
    /// </summary>
    public static bool TryParse([NotNullWhen(true)] string? text, [NotNullWhen(true)] out ReadPosition? position)
    {
        position = text is not null && LogSequenceNumber().IsMatch(text) ? new ReadPosition(text) : null;
        return position is not null;
    }

    public override string ToString() => Value;

    // \A and \z, not ^ and $: $ would also match before a trailing newline.
    [GeneratedRegex(@"\A[0-9A-Fa-f]{1,8}/[0-9A-Fa-f]{1,8}\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex LogSequenceNumber();
}
