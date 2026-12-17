namespace Accounting.Domain.Journal;

/// <summary>
/// What a journal entry records. Together with the source business id (top-up, transfer, withdrawal or entry id) the
/// kind is the entry's business key: there is at most one entry per kind and source.
/// </summary>
public static class EntryKind
{
    /// <summary><c>wallet.topped-up.v1</c>: source = top-up id.</summary>
    public const string TopUp = "top-up";

    /// <summary><c>wallet.transfer-screening-requested.v1</c>: the sender's funds go on hold. Source = transfer id.</summary>
    public const string TransferHold = "transfer-hold";

    /// <summary><c>wallet.transfer-completed.v1</c>: the hold is captured, the recipient credited.</summary>
    public const string TransferCompleted = "transfer-completed";

    /// <summary><c>wallet.transfer-rejected.v1</c>: the hold is released to the sender.</summary>
    public const string TransferReleased = "transfer-released";

    /// <summary><c>wallet.payout-requested.v1</c>: the withdrawal's funds go on hold. Source = withdrawal id.</summary>
    public const string WithdrawalHold = "withdrawal-hold";

    /// <summary><c>wallet.withdrawal-completed.v1</c>: Wallet captured the hold.</summary>
    public const string WithdrawalCompleted = "withdrawal-completed";

    /// <summary><c>wallet.withdrawal-failed.v1</c>: the hold is released to the customer.</summary>
    public const string WithdrawalReleased = "withdrawal-released";

    /// <summary><c>payout.succeeded.v1</c>: the bank paid the withdrawal out. Source = withdrawal id.</summary>
    public const string PayoutSettled = "payout-settled";

    /// <summary>An operator's correction: the mirror image of another entry. Source = the reversed entry's id.</summary>
    public const string Reversal = "reversal";

    public static IReadOnlyList<string> All { get; } =
    [
        TopUp, TransferHold, TransferCompleted, TransferReleased,
        WithdrawalHold, WithdrawalCompleted, WithdrawalReleased, PayoutSettled, Reversal,
    ];

    /// <summary>The entries of a withdrawal that carry its amount (Wallet's three withdrawal events).</summary>
    public static IReadOnlyList<string> WithdrawalKinds { get; } = [WithdrawalHold, WithdrawalCompleted, WithdrawalReleased];

    public static bool IsKnown(string? kind) => kind is not null && All.Contains(kind);
}
