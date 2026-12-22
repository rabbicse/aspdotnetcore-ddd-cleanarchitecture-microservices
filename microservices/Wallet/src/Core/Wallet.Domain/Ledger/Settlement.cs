using Wallet.Domain.SeedWork;

namespace Wallet.Domain.Ledger;

/// <summary>
/// What a money-moving transition (a top-up, transfer or withdrawal completing) did: <see cref="Posting"/> is the
/// balanced ledger posting to append in the same unit of work when it was <see cref="TransitionOutcome.Applied"/>, and
/// null when the transition changed nothing (<see cref="TransitionOutcome.AlreadyDone"/> or
/// <see cref="TransitionOutcome.Contradicted"/>).
/// </summary>
public sealed class Settlement
{
    /// <summary>The same answer twice: nothing posted.</summary>
    public static readonly Settlement AlreadyDone = new(TransitionOutcome.AlreadyDone, null);

    /// <summary>A contradicting answer for a finished saga: nothing posted.</summary>
    public static readonly Settlement Contradicted = new(TransitionOutcome.Contradicted, null);

    private Settlement(TransitionOutcome outcome, Posting? posting)
    {
        Outcome = outcome;
        Posting = posting;
    }

    public TransitionOutcome Outcome { get; }

    /// <summary>The posting to append; null unless <see cref="Outcome"/> is <see cref="TransitionOutcome.Applied"/>.</summary>
    public Posting? Posting { get; }

    internal static Settlement Posted(Posting posting)
    {
        ArgumentNullException.ThrowIfNull(posting);
        return new Settlement(TransitionOutcome.Applied, posting);
    }

    /// <summary>The settlement of a transition that changed nothing.</summary>
    internal static Settlement Unchanged(TransitionOutcome outcome) => outcome switch
    {
        TransitionOutcome.AlreadyDone => AlreadyDone,
        TransitionOutcome.Contradicted => Contradicted,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Only an unchanged outcome has no posting."),
    };
}
