using Grpc.Core;
using KurrentDB.Client;

namespace KYC.EventStore.EventStoreDB.Infrastructure;

/// <summary>
/// Retries a call to the event store that failed because the node it went to stopped being the leader (an election in
/// a cluster, or a node going away). The client reconnects to the new leader by itself (gossip discovery,
/// <c>nodePreference=leader</c>); without a retry, the call that was in flight at that moment would fail its request.
/// </summary>
/// <remarks>
/// Safe for appends: they carry an expected revision and their events' ids, and EventStoreDB treats the same events
/// appended again at the same expected revision as already written (idempotent), so an append whose first attempt was
/// committed before the connection broke succeeds again without a second copy. Optimistic concurrency is untouched: a
/// <see cref="WrongExpectedVersionException"/> is never retried.
/// </remarks>
public static class EventStoreRetry
{
    /// <summary>The waits before the second and the third attempt; there is no fourth.</summary>
    public static readonly IReadOnlyList<TimeSpan> Delays = [TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(1)];

    /// <summary>
    /// A failure that a later attempt can get past: the node is not (or no longer) the leader, the client could not
    /// find a leader yet, the node is shutting down or starting ("Server Is Not Ready"), the connection broke, or the
    /// call timed out with its outcome unknown (an append the old leader could not replicate before it went away:
    /// the server answers "Timeout"; a repeat either finds it written or writes it).
    /// </summary>
    public static bool IsTransient(Exception exception) => exception switch
    {
        NotLeaderException => true,
        DiscoveryException => true,
        RpcException { StatusCode: StatusCode.Unavailable or StatusCode.DeadlineExceeded } => true,
        // KurrentDB.Client 1.6.1 does not map the batch append's ServerIsNotReady answer (a leader that is shutting
        // down sends it) and throws this instead (seen in the leader-stop drill); a repeat is idempotent either way.
        InvalidOperationException { Message: var message }
            when message.Contains(ServerIsNotReady, StringComparison.Ordinal) => true,
        _ => false,
    };

    private const string ServerIsNotReady = "Server Is Not Ready";

    /// <summary>Runs <paramref name="operation"/>, again after each of <see cref="Delays"/> while it fails transiently.</summary>
    /// <param name="onRetry">Told about each transient failure before the wait (attempt number from 1, the exception).</param>
    public static async Task<T> ExecuteAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        TimeProvider clock,
        Action<int, Exception>? onRetry,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(clock);

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await operation(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (attempt <= Delays.Count
                                              && !cancellationToken.IsCancellationRequested
                                              && IsTransient(exception))
            {
                onRetry?.Invoke(attempt, exception);
                await Task.Delay(Delays[attempt - 1], clock, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
