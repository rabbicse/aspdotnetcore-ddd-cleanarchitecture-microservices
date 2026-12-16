namespace Screening.Domain.ScreeningChecks;

/// <summary>What a check screened.</summary>
public enum ScreeningKind
{
    /// <summary>A customer's name, at onboarding or after their details changed (cases 1–2).</summary>
    Customer = 1,

    /// <summary>A transfer, on Wallet's request (cases 4–5).</summary>
    Transfer = 2,
}

/// <summary>The outcome of a check. A check is finished when it is created: there is no pending state.</summary>
public enum ScreeningStatus
{
    /// <summary>Nothing matched; the subject may go ahead.</summary>
    Cleared = 1,

    /// <summary>A rule matched; <see cref="ScreeningCheck.ReasonCode"/> says which.</summary>
    Flagged = 2,
}

/// <summary>
/// The reason codes a flag carries (docs/events.md). A code, never the matched list entry or a name.
/// </summary>
public static class ReasonCodes
{
    /// <summary>A customer's name matched the sanctions list.</summary>
    public const string SanctionsMatch = "sanctions-match";

    /// <summary>A transfer's amount is above the single-transfer limit.</summary>
    public const string AmountOverLimit = "amount-over-limit";

    /// <summary>A transfer's recipient was flagged at onboarding (their latest customer check).</summary>
    public const string RecipientFlagged = "recipient-flagged";

    /// <summary>
    /// A transfer's sender was flagged at onboarding (their latest customer check). Not yet in docs/events.md, which
    /// lists only <see cref="AmountOverLimit"/> and <see cref="RecipientFlagged"/> for transfers.
    /// </summary>
    public const string SenderFlagged = "sender-flagged";
}
