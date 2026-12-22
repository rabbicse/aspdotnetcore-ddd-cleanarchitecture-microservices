using Wallet.Domain.Ledger;
using Wallet.Domain.SeedWork;

namespace Wallet.Domain.Transfers;

/// <summary>
/// What clearing a transfer did (<see cref="Transfer.Complete"/>, <see cref="Transfer.StartSettlement"/>,
/// <see cref="Transfer.Refund"/>): the balanced <see cref="Posting"/> to append and the recipient's
/// <see cref="Receipt"/> to add in the same unit of work when <see cref="TransitionOutcome.Applied"/>; neither when the
/// transition changed nothing.
/// </summary>
public sealed class TransferSettlement
{
    private TransferSettlement(TransitionOutcome outcome, Posting? posting, TransferReceipt? receipt)
    {
        Outcome = outcome;
        Posting = posting;
        Receipt = receipt;
    }

    public TransitionOutcome Outcome { get; }

    /// <summary>The posting to append: both wallets, a leg through the clearing account, or a refund; null if none.</summary>
    public Posting? Posting { get; }

    /// <summary>The recipient's receipt to add (one transaction only; the credit leg writes its own); null if none.</summary>
    public TransferReceipt? Receipt { get; }

    internal static TransferSettlement Applied(Posting? posting, TransferReceipt? receipt) =>
        new(TransitionOutcome.Applied, posting, receipt);

    internal static TransferSettlement Unchanged(TransitionOutcome outcome) =>
        outcome == TransitionOutcome.Applied
            ? throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "An applied transition says what it posted.")
            : new TransferSettlement(outcome, null, null);
}
