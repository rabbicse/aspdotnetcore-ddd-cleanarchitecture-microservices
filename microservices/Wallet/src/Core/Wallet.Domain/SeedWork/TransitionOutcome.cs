namespace Wallet.Domain.SeedWork;

/// <summary>
/// What a transition of a saga or of a wallet's lifecycle did. Transitions are idempotent by state: only
/// <see cref="Applied"/> changed the aggregate (and raised a domain event); the other outcomes changed nothing, and the
/// use case only logs them. A consumer never fails on them, so a repeated or late message is absorbed, not
/// dead-lettered.
/// </summary>
public enum TransitionOutcome
{
    /// <summary>The state changed and a domain event was raised.</summary>
    Applied,

    /// <summary>The aggregate is already in the asked-for state (the same answer twice): nothing changed, no event.</summary>
    AlreadyDone,

    /// <summary>
    /// The aggregate already finished another way (a late, contradicting answer, or a closed wallet asked to change):
    /// nothing changed, no event. Worth a warning: the other service should have answered once.
    /// </summary>
    Contradicted,

    /// <summary>
    /// The fact is older than the one the aggregate already follows (a dead letter replayed late, say): nothing changed,
    /// no event. Applying it would undo a newer fact.
    /// </summary>
    Outdated,

    /// <summary>A timed transition whose deadline has not passed yet: nothing changed, no event.</summary>
    NotDue,
}
