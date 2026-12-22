using System.Diagnostics.CodeAnalysis;
using Accounting.Domain.SeedWork;

namespace Accounting.Domain.Journal;

/// <summary>
/// What a journal entry records. Together with the source business id (top-up, transfer, withdrawal or entry id) the
/// kind is the entry's business key: there is at most one entry per kind and source. A closed set: every kind is one
/// of the instances below, stored as its <see cref="Code"/> (<c>top-up</c>, …).
/// </summary>
public sealed record EntryKind
{
    private EntryKind(string code) => Code = code;

    /// <summary>The stored and published name (<c>journal_entries.kind</c>, the API's <c>kind</c>).</summary>
    public string Code { get; }

    /// <summary><c>wallet.topped-up.v1</c>: source = top-up id.</summary>
    public static EntryKind TopUp { get; } = new("top-up");

    /// <summary><c>wallet.transfer-screening-requested.v1</c>: the sender's funds go on hold. Source = transfer id.</summary>
    public static EntryKind TransferHold { get; } = new("transfer-hold");

    /// <summary><c>wallet.transfer-completed.v1</c>: the hold is captured, the recipient credited.</summary>
    public static EntryKind TransferCompleted { get; } = new("transfer-completed");

    /// <summary><c>wallet.transfer-rejected.v1</c>: the hold is released to the sender.</summary>
    public static EntryKind TransferReleased { get; } = new("transfer-released");

    /// <summary><c>wallet.payout-requested.v1</c>: the withdrawal's funds go on hold. Source = withdrawal id.</summary>
    public static EntryKind WithdrawalHold { get; } = new("withdrawal-hold");

    /// <summary><c>wallet.withdrawal-completed.v1</c>: Wallet captured the hold.</summary>
    public static EntryKind WithdrawalCompleted { get; } = new("withdrawal-completed");

    /// <summary><c>wallet.withdrawal-failed.v1</c>: the hold is released to the customer.</summary>
    public static EntryKind WithdrawalReleased { get; } = new("withdrawal-released");

    /// <summary><c>payout.succeeded.v1</c>: the bank paid the withdrawal out. Source = withdrawal id.</summary>
    public static EntryKind PayoutSettled { get; } = new("payout-settled");

    /// <summary>An operator's correction: the mirror image of another entry. Source = the reversed entry's id.</summary>
    public static EntryKind Reversal { get; } = new("reversal");

    // Declared after the instances: static initializers run in textual order.
    public static IReadOnlyList<EntryKind> All { get; } =
    [
        TopUp, TransferHold, TransferCompleted, TransferReleased,
        WithdrawalHold, WithdrawalCompleted, WithdrawalReleased, PayoutSettled, Reversal,
    ];

    /// <summary>The entries of a withdrawal that carry its amount (Wallet's three withdrawal events).</summary>
    public static IReadOnlyList<EntryKind> WithdrawalKinds { get; } = [WithdrawalHold, WithdrawalCompleted, WithdrawalReleased];

    /// <summary>The kind with <paramref name="code"/>.</summary>
    /// <exception cref="DomainException"><paramref name="code"/> is not a known kind.</exception>
    public static EntryKind Create(string? code) =>
        TryParse(code, out var kind) ? kind : throw new DomainException($"Unknown entry kind '{code}'.");

    /// <summary>The kind with <paramref name="code"/>, if there is one (an API filter).</summary>
    public static bool TryParse(string? code, [NotNullWhen(true)] out EntryKind? kind)
    {
        kind = All.FirstOrDefault(candidate => string.Equals(candidate.Code, code, StringComparison.Ordinal));
        return kind is not null;
    }

    /// <summary>Rebuilds a stored kind (the EF value converter).</summary>
    /// <exception cref="InvalidOperationException">The stored code is not a known kind.</exception>
    internal static EntryKind Restore(string code) =>
        TryParse(code, out var kind) ? kind : throw new InvalidOperationException($"Stored entry kind '{code}' is unknown.");

    public override string ToString() => Code;
}
