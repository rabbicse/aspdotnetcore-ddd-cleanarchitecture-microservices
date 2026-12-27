using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Wallet.Application.Abstractions.ReadConsistency;

namespace Wallet.Infrastructure.Persistence.Reads;

/// <summary>
/// Decides where a GET that carries <c>X-Read-After</c> reads (scoped, run before the handler): it waits for the
/// standby to replay the position (<see cref="IReadConsistency.WaitForReplicaAsync"/>); <c>success</c> or
/// <c>not in recovery</c> keep the read on the read connection, a timeout or a failed wait moves it to the primary
/// (logged and counted: <see cref="ReadConsistencyMetrics.FallbacksName"/>). A GET without the header never waits.
/// </summary>
/// <remarks>
/// With several physical shards a client sends one position per shard it wrote to (<see cref="ReadPosition.TryParseList"/>):
/// each is waited for on its shard's standby, one after the other (a standby that has replayed already answers at once),
/// and the first that falls back sends the whole request to the primary.
/// </remarks>
public sealed partial class ReadAfterWriteRouter(
    IReadConsistency consistency,
    ReadRoute route,
    ReadConsistencyMetrics metrics,
    ILogger<ReadAfterWriteRouter> logger)
{
    /// <summary>Waits for every position (one per shard); the request reads the primary after the first that falls back.</summary>
    public async Task<ReadSource> PrepareAsync(IReadOnlyList<ReadPosition> positions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(positions);
        foreach (var position in positions)
        {
            if (await PrepareAsync(position, cancellationToken).ConfigureAwait(false) == ReadSource.Primary)
            {
                break;
            }
        }

        return route.Source;
    }

    public async Task<ReadSource> PrepareAsync(ReadPosition position, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(position);
        var started = Stopwatch.GetTimestamp();
        var outcome = await consistency.WaitForReplicaAsync(position, cancellationToken).ConfigureAwait(false);
        metrics.Waited(Describe(outcome), Stopwatch.GetElapsedTime(started));

        switch (outcome)
        {
            case ReplicaWaitOutcome.Reached:
            case ReplicaWaitOutcome.NotInRecovery:
                return route.Source;
            case ReplicaWaitOutcome.TimedOut:
                LogFallback(logger, position.Value, "the standby had not replayed it in time");
                metrics.FellBack("timeout");
                break;
            default:
                LogFallback(logger, position.Value, "the wait for the standby failed");
                metrics.FellBack("error");
                break;
        }

        route.ReadFromPrimary();
        return route.Source;
    }

    private static string Describe(ReplicaWaitOutcome outcome) => outcome switch
    {
        ReplicaWaitOutcome.Reached => "success",
        ReplicaWaitOutcome.NotInRecovery => "not_in_recovery",
        ReplicaWaitOutcome.TimedOut => "timeout",
        _ => "error",
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading from the primary after {Position}: {Reason}.")]
    private static partial void LogFallback(ILogger logger, string position, string reason);
}
