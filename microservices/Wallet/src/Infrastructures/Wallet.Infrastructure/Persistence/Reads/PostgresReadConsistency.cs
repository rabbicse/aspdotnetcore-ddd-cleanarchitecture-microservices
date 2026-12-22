using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using Wallet.Application.Abstractions.ReadConsistency;
using Wallet.Infrastructure.Sharding;

namespace Wallet.Infrastructure.Persistence.Reads;

/// <summary>
/// <see cref="IReadConsistency"/> on PostgreSQL 19. The write position is <c>pg_current_wal_insert_lsn()</c> on the
/// write connection, read after the command committed (so it is at or past its commit record); the wait is
/// <c>WAIT FOR LSN '...' WITH (MODE 'standby_replay', TIMEOUT '...', NO_THROW)</c> on the read connection, as its own
/// autocommit statement: WAIT must be top level, outside a transaction that holds a snapshot, and with no locks held
/// (a standby wait that holds locks can deadlock recovery). Through PgBouncer in transaction mode the WAIT and the
/// query after it may run on different server connections, which is still correct: replay is per server, so every
/// connection to that standby sees what it has replayed.
/// </summary>
/// <remarks>
/// WAIT takes no bind parameters (<c>WAIT FOR LSN $1</c> is a syntax error), so the position is written into the
/// statement as a literal. That is safe only because a <see cref="ReadPosition"/> is exactly <c>hex/hex</c>: no quote,
/// space or newline can get in. On another provider (SQLite in tests) there is no position and nothing to wait for.
/// <para>Sharded: the position is stamped with the physical shard of the scope that wrote (<c>wallet:16/B374D848</c>),
/// and the wait runs on that shard's standby. A token without a shard is the first shard's; one naming a shard the map
/// does not know is answered as a failed wait (the read goes to the primary).</para>
/// </remarks>
internal sealed partial class PostgresReadConsistency(
    WalletDbContext writeContext,
    ReadReplica replica,
    IOptions<ReadConsistencyOptions> options,
    ILogger<PostgresReadConsistency> logger,
    ShardSession? shard = null) : IReadConsistency
{
    private const string WritePositionSql = """SELECT pg_current_wal_insert_lsn()::text AS "Value" """;

    public async Task<ReadPosition?> GetWritePositionAsync(CancellationToken cancellationToken)
    {
        if (!writeContext.Database.IsNpgsql())
        {
            return null;
        }

        try
        {
            var values = await writeContext.Database.SqlQueryRaw<string>(WritePositionSql)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            if (values is [var text] && ReadPosition.TryParse(text, out var position))
            {
                return shard is null ? position : position.OnShard(shard.Current.Name);
            }

            LogUnexpectedPosition(logger, string.Join(",", values));
            return null;
        }
        catch (NpgsqlException exception) when (!cancellationToken.IsCancellationRequested)
        {
            // The write committed; without a position the client's next read may only be a little stale.
            LogWritePositionFailed(logger, exception);
            return null;
        }
    }

    public async Task<ReplicaWaitOutcome> WaitForReplicaAsync(ReadPosition position, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(position);
        if (!replica.TryGet(position.Shard, out var standby))
        {
            LogUnknownShard(logger, position.Token);
            return ReplicaWaitOutcome.Failed;
        }

        if (standby is null)
        {
            return ReplicaWaitOutcome.NotInRecovery; // the queries read the primary
        }

        var timeout = options.Value.WaitTimeout;
        try
        {
            await using var connection = new NpgsqlConnection(standby);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = new NpgsqlCommand(WaitStatement(position, timeout), connection)
            {
                CommandTimeout = (int)Math.Min(int.MaxValue, Math.Ceiling(timeout.TotalSeconds) + 5),
            };
            var status = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
            switch (status)
            {
                case "success":
                    return ReplicaWaitOutcome.Reached;
                case "not in recovery":
                    return ReplicaWaitOutcome.NotInRecovery;
                case "timeout":
                    return ReplicaWaitOutcome.TimedOut;
                default:
                    LogUnexpectedStatus(logger, status);
                    return ReplicaWaitOutcome.Failed;
            }
        }
        catch (NpgsqlException exception) when (!cancellationToken.IsCancellationRequested)
        {
            LogWaitFailed(logger, position.Value, exception);
            return ReplicaWaitOutcome.Failed;
        }
    }

    /// <summary>
    /// The WAIT statement. The timeout is whole milliseconds, rounded up and at least 1 (0 would wait forever).
    /// </summary>
    internal static string WaitStatement(ReadPosition position, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(position);
        var milliseconds = Math.Max(1L, (long)Math.Ceiling(timeout.TotalMilliseconds));
        return string.Create(CultureInfo.InvariantCulture,
            $"WAIT FOR LSN '{position.Value}' WITH (MODE 'standby_replay', TIMEOUT '{milliseconds}ms', NO_THROW)");
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not read the primary's write position.")]
    private static partial void LogWritePositionFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The primary's write position '{Value}' is not an LSN.")]
    private static partial void LogUnexpectedPosition(ILogger logger, string value);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Waiting for the standby to replay {Position} failed.")]
    private static partial void LogWaitFailed(ILogger logger, string position, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The read position {Position} names a shard the shard map does not know.")]
    private static partial void LogUnknownShard(ILogger logger, string position);

    [LoggerMessage(Level = LogLevel.Warning, Message = "WAIT FOR LSN answered an unknown status '{Status}'.")]
    private static partial void LogUnexpectedStatus(ILogger logger, string? status);
}
