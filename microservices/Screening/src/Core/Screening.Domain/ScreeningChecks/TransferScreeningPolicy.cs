namespace Screening.Domain.ScreeningChecks;

/// <summary>
/// The rules a transfer is screened with (cases 4–5), in the order they are applied, and what makes a party of a
/// transfer flagged. A domain service: <see cref="ScreeningCheck.ScreenTransfer"/> applies it, so no use case decides.
/// </summary>
public static class TransferScreeningPolicy
{
    /// <summary>
    /// The single-transfer limit: 50,000 BDT in minor units (poisha, 1 BDT = 100). A transfer of exactly the limit is
    /// cleared; one poisha more is flagged.
    /// </summary>
    public const long SingleTransferLimit = 50_000L * 100;

    /// <summary>
    /// The reason code of the first rule the transfer breaks, or <see langword="null"/> when it breaks none: the amount
    /// first, then the recipient, then the sender (<see cref="IsFlaggedParty"/>).
    /// </summary>
    /// <param name="amount">The transfer's amount.</param>
    /// <param name="latestSenderCheck">The sender's latest customer check; <see langword="null"/> if Screening never screened them.</param>
    /// <param name="latestRecipientCheck">The recipient's latest customer check; <see langword="null"/> if never screened.</param>
    public static string? Evaluate(Money amount, ScreeningCheck? latestSenderCheck, ScreeningCheck? latestRecipientCheck)
    {
        ArgumentNullException.ThrowIfNull(amount);

        if (amount.MinorUnits > SingleTransferLimit)
        {
            return ReasonCodes.AmountOverLimit;
        }

        if (IsFlaggedParty(latestRecipientCheck))
        {
            return ReasonCodes.RecipientFlagged;
        }

        return IsFlaggedParty(latestSenderCheck) ? ReasonCodes.SenderFlagged : null;
    }

    /// <summary>
    /// Whether a party is flagged: their latest customer check (the screening of the newest version of their details)
    /// is <see cref="ScreeningStatus.Flagged"/>. A customer Screening has never screened is not flagged, and a check
    /// whose name was erased (retention) keeps its outcome, so it still counts.
    /// </summary>
    public static bool IsFlaggedParty(ScreeningCheck? latestCustomerCheck) =>
        latestCustomerCheck is { Kind: ScreeningKind.Customer, IsFlagged: true };
}
