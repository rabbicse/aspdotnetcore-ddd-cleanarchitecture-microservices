using Grpc.Core;
using KurrentDB.Client;
using KYC.EventStore.EventStoreDB.Infrastructure;

namespace KYC.Infrastructure.UnitTests.Write;

/// <summary>
/// <see cref="EventStoreRetry"/>: a call that failed on a leader change is tried again (twice at most), anything else
/// is not.
/// </summary>
public sealed class EventStoreRetryTests
{
    [Fact]
    public async Task A_call_that_fails_on_a_leader_change_succeeds_on_a_later_attempt()
    {
        var clock = new RecordingTimeProvider();
        var failures = new Queue<Exception>([new NotLeaderException("eventstore-2", 2113), Unavailable()]);
        var retried = new List<int>();
        var calls = 0;

        var result = await EventStoreRetry.ExecuteAsync(
            _ =>
            {
                calls++;
                return failures.TryDequeue(out var failure) ? Task.FromException<int>(failure) : Task.FromResult(42);
            },
            clock,
            (attempt, _) => retried.Add(attempt),
            CancellationToken.None);

        Assert.Equal(42, result);
        Assert.Equal(3, calls);
        Assert.Equal([1, 2], retried);
        Assert.Equal(EventStoreRetry.Delays, clock.Delays);
    }

    [Fact]
    public async Task It_gives_up_after_the_third_attempt_with_the_last_failure()
    {
        var calls = 0;

        var thrown = await Assert.ThrowsAsync<RpcException>(() => EventStoreRetry.ExecuteAsync<int>(
            _ =>
            {
                calls++;
                throw Unavailable();
            },
            new RecordingTimeProvider(),
            null,
            CancellationToken.None));

        Assert.Equal(StatusCode.Unavailable, thrown.StatusCode);
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task Other_failures_are_not_retried()
    {
        var calls = 0;

        await Assert.ThrowsAsync<InvalidOperationException>(() => EventStoreRetry.ExecuteAsync<int>(
            _ =>
            {
                calls++;
                throw new InvalidOperationException("not transient");
            },
            new RecordingTimeProvider(),
            null,
            CancellationToken.None));

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task A_cancelled_call_is_not_retried()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var calls = 0;

        await Assert.ThrowsAsync<RpcException>(() => EventStoreRetry.ExecuteAsync<int>(
            _ =>
            {
                calls++;
                throw Unavailable();
            },
            new RecordingTimeProvider(),
            null,
            cancelled.Token));

        Assert.Equal(1, calls);
    }

    [Fact]
    public void Only_leader_changes_and_lost_connections_are_transient()
    {
        Assert.True(EventStoreRetry.IsTransient(new NotLeaderException("eventstore-3", 2113)));
        Assert.True(EventStoreRetry.IsTransient(new DiscoveryException("no leader yet")));
        Assert.True(EventStoreRetry.IsTransient(Unavailable()));
        // The old leader's answer to an append it could not replicate before it stopped: outcome unknown.
        Assert.True(EventStoreRetry.IsTransient(new RpcException(new Status(StatusCode.DeadlineExceeded, "Timeout"))));
        // KurrentDB.Client 1.6.1's answer to a batch append on a leader that is shutting down.
        Assert.True(EventStoreRetry.IsTransient(new InvalidOperationException("Could not recognize Server Is Not Ready")));

        // Optimistic concurrency and everything else go straight to the caller.
        Assert.False(EventStoreRetry.IsTransient(new RpcException(new Status(StatusCode.PermissionDenied, "no"))));
        Assert.False(EventStoreRetry.IsTransient(new OperationCanceledException()));
        Assert.False(EventStoreRetry.IsTransient(new InvalidOperationException()));
    }

    private static RpcException Unavailable() => new(new Status(StatusCode.Unavailable, "connection reset"));

    /// <summary>Records the waits asked for and lets every one of them pass at once.</summary>
    private sealed class RecordingTimeProvider : TimeProvider
    {
        public List<TimeSpan> Delays { get; } = [];

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Delays.Add(dueTime);
            return base.CreateTimer(callback, state, TimeSpan.Zero, period);
        }
    }
}
