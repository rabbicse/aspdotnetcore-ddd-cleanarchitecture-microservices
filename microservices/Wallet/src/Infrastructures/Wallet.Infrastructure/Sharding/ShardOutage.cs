using Npgsql;

namespace Wallet.Infrastructure.Sharding;

/// <summary>
/// Tells a shard that cannot be reached (its primary stopped, restarting or failing over, PgBouncer refusing logins to
/// it) from every other failure (docs/design/11-postgres-sharding-plan.md, section 8, "When a shard is down"). Such a
/// failure says nothing about the request or the message: the same work succeeds once the shard answers again, so the
/// API answers <c>503</c> with <c>Retry-After</c> and the consumer waits and retries instead of dead-lettering.
/// </summary>
/// <remarks>
/// Recognised anywhere in the exception's chain (EF Core wraps the driver's exception on save): an
/// <see cref="NpgsqlException"/> without a server answer that Npgsql calls transient (socket, I/O, timeout), or a
/// <see cref="PostgresException"/> of class <c>08</c> (connection exception; PgBouncer sends all its own errors, such
/// as "server login has been failing" and "query_wait_timeout", as <c>08P01</c>), <c>57P01</c>-<c>57P03</c> (the
/// server shutting down or starting up) or <c>53300</c> (too many connections). Any other server error (a constraint,
/// a serialization failure, a syntax error) is not an outage: it is the request's or the message's own.
/// </remarks>
public static class ShardOutage
{
    /// <summary>How long a client should wait before it retries (PgBouncer retries a failed server login every 2 s).</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(5);

    /// <summary>Whether <paramref name="exception"/> (or one it wraps) means the shard's database cannot be reached.</summary>
    public static bool IsUnavailable(Exception? exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            switch (current)
            {
                case PostgresException postgres:
                    return IsUnavailableState(postgres.SqlState);
                case NpgsqlException npgsql when npgsql.IsTransient:
                    return true;
                case AggregateException aggregate when aggregate.InnerExceptions.Count > 0:
                    return aggregate.InnerExceptions.All(IsUnavailable);
            }
        }

        return false;
    }

    /// <summary>Whether a server error's SQLSTATE says the server cannot be used right now (not the statement's fault).</summary>
    public static bool IsUnavailableState(string? sqlState) =>
        sqlState is not null
        && (sqlState.StartsWith("08", StringComparison.Ordinal)
            || sqlState is PostgresErrorCodes.AdminShutdown or PostgresErrorCodes.CrashShutdown
                or PostgresErrorCodes.CannotConnectNow or PostgresErrorCodes.TooManyConnections);
}
