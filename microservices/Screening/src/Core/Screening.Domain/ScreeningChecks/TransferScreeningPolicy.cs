namespace Screening.Domain.ScreeningChecks;

/// <summary>The rules a transfer is screened with (cases 4–5), in the order they are applied.</summary>
public static class TransferRules
{
    /// <summary>The only currency the wallet knows (docs/events.md).</summary>
    public const string Currency = "BDT";

    /// <summary>
    /// The single-transfer limit: 50,000 BDT in minor units (poisha, 1 BDT = 100). A transfer of exactly the limit is
    /// cleared; one poisha more is flagged.
    /// </summary>
    public const long SingleTransferLimit = 50_000L * 100;

    /// <summary>
    /// The reason code of the first rule the transfer breaks, or <see langword="null"/> when it breaks none:
    /// the amount first, then the recipient, then the sender (flagged at onboarding means their latest customer
    /// check is <see cref="ScreeningStatus.Flagged"/>).
    /// </summary>
    public static string? Evaluate(long amount, bool senderFlagged, bool recipientFlagged)
    {
        if (amount > SingleTransferLimit)
        {
            return ReasonCodes.AmountOverLimit;
        }

        if (recipientFlagged)
        {
            return ReasonCodes.RecipientFlagged;
        }

        return senderFlagged ? ReasonCodes.SenderFlagged : null;
    }
}
