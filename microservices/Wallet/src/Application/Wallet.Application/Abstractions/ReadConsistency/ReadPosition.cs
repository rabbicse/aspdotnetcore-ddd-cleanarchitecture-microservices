using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace Wallet.Application.Abstractions.ReadConsistency;

/// <summary>
/// A position in a primary's write-ahead log, after a write committed: the <c>X-Read-After</c> token a write answers
/// with and a later read sends back. It is a PostgreSQL LSN (<c>16/B374D848</c>: two hex numbers of up to 8 digits),
/// prefixed with the physical shard that wrote it (<c>wallet:16/B374D848</c>; docs/design/11-postgres-sharding-plan.md),
/// and nothing else is accepted, because the LSN is written into <c>WAIT FOR LSN '...'</c> as a literal (WAIT takes no
/// bind parameters). The bare <c>&lt;lsn&gt;</c> form of tokens issued before sharding is still read, as the
/// position of the first shard.
/// </summary>
public sealed partial record ReadPosition
{
    private ReadPosition(string? shard, string value)
    {
        Shard = shard;
        Value = value;
    }

    /// <summary>The LSN as PostgreSQL prints it (what <c>WAIT FOR LSN</c> waits for).</summary>
    public string Value { get; }

    /// <summary>The physical shard whose log it is; null for a token without one (the first shard).</summary>
    public string? Shard { get; }

    /// <summary>The token as sent in <c>X-Read-After</c>: <c>&lt;shard&gt;:&lt;lsn&gt;</c>, or the bare LSN without a shard.</summary>
    public string Token => Shard is null ? Value : $"{Shard}:{Value}";

    /// <summary>
    /// <paramref name="text"/> as a position, if it is exactly <c>hex/hex</c> (1 to 8 hex digits each side), optionally
    /// after a shard name (1 to 40 of <c>a-z</c>, <c>0-9</c>, <c>_</c>) and a colon, with nothing around it: no
    /// spaces, quotes, newline or second value.
    /// </summary>
    public static bool TryParse([NotNullWhen(true)] string? text, [NotNullWhen(true)] out ReadPosition? position)
    {
        var match = text is null ? null : TokenPattern().Match(text);
        position = match is { Success: true }
            ? new ReadPosition(match.Groups["shard"].Success ? match.Groups["shard"].Value : null, match.Groups["lsn"].Value)
            : null;
        return position is not null;
    }

    /// <summary>The most positions one <c>X-Read-After</c> header may carry (one per physical shard).</summary>
    public const int MaxPositionsPerHeader = 16;

    /// <summary>
    /// The value of an <c>X-Read-After</c> header: one position, or one per physical shard separated by commas
    /// (<c>wallet:0/16B3748, wallet_02:0/2A1F00</c>), each as <see cref="TryParse"/> reads it. False when any part is not
    /// a position, when two parts name the same shard (a bare LSN counts as the first shard), or past
    /// <see cref="MaxPositionsPerHeader"/>.
    /// </summary>
    public static bool TryParseList([NotNullWhen(true)] string? text, [NotNullWhen(true)] out IReadOnlyList<ReadPosition>? positions)
    {
        positions = null;
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        var parts = text.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length > MaxPositionsPerHeader)
        {
            return false;
        }

        var parsed = new List<ReadPosition>(parts.Length);
        foreach (var part in parts)
        {
            if (!TryParse(part, out var position) || parsed.Any(other => other.Shard == position.Shard))
            {
                return false;
            }

            parsed.Add(position);
        }

        positions = parsed;
        return true;
    }

    /// <summary>The same position, stamped with the shard that wrote it.</summary>
    public ReadPosition OnShard(string shard)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(shard);
        return TryParse($"{shard}:{Value}", out var stamped)
            ? stamped
            : throw new ArgumentException($"'{shard}' is not a shard name.", nameof(shard));
    }

    public override string ToString() => Token;

    // \A and \z, not ^ and $: $ would also match before a trailing newline.
    [GeneratedRegex(@"\A(?:(?<shard>[a-z0-9_]{1,40}):)?(?<lsn>[0-9A-Fa-f]{1,8}/[0-9A-Fa-f]{1,8})\z",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 100)]
    private static partial Regex TokenPattern();
}
