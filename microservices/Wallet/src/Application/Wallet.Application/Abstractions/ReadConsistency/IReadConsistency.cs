namespace Wallet.Application.Abstractions.ReadConsistency;

/// <summary>
/// Read-your-writes when queries read a standby (port; PostgreSQL in the infrastructure). A write tells the client
/// where the primary's log stood after its commit (<see cref="GetWritePositionAsync"/>); a later read waits until the
/// standby has replayed that far (<see cref="WaitForReplicaAsync"/>) before it reads. Never part of the domain.
/// </summary>
public interface IReadConsistency
{
    /// <summary>
    /// The primary's current log position (taken after the write committed, so it is at or past the commit record),
    /// or <see langword="null"/> when the store has no such thing (SQLite in tests) or it could not be read.
    /// </summary>
    Task<ReadPosition?> GetWritePositionAsync(CancellationToken cancellationToken);

    /// <summary>Waits, up to the configured timeout, until the read connection has replayed <paramref name="position"/>.</summary>
    Task<ReplicaWaitOutcome> WaitForReplicaAsync(ReadPosition position, CancellationToken cancellationToken);
}

/// <summary>What a wait for the standby ended with.</summary>
public enum ReplicaWaitOutcome
{
    /// <summary>The standby has replayed the position: it shows the write.</summary>
    Reached,

    /// <summary>The read connection is not a standby (it is the primary, or was promoted): it shows the write.</summary>
    NotInRecovery,

    /// <summary>The standby is still behind after the timeout: read from the primary instead.</summary>
    TimedOut,

    /// <summary>The wait itself failed (standby unreachable, no <c>WAIT</c> support): read from the primary instead.</summary>
    Failed,
}
