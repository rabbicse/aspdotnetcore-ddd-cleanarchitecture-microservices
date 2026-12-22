using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Wallet.Infrastructure.Persistence.Reads;

/// <summary>
/// What a single-row read (a wallet, top-up, transfer or withdrawal by its id, a wallet by customer or owner) does when
/// the standby does not have the row: it asks the primary once, and the rest of the request reads the primary too
/// (<see cref="ReadRoute.ReadFromPrimary"/>), so one answer never mixes the two. Ids are made by the server, so a
/// client that holds one got it from a write; without <c>X-Read-After</c> a miss on the standby is far more often
/// replication lag than a real 404, and a 404 is what clients treat as final (a <c>GET</c> of the top-up a
/// <c>POST</c> just created must not say it does not exist). Misses are rare and a key lookup on the primary is
/// cheap, so the standby still serves every read that finds its row, and lists stay on the standby (a list that
/// lacks the newest row is stale, not wrong; <c>X-Read-After</c> covers it).
/// </summary>
/// <remarks>
/// Counted on <see cref="ReadConsistencyMetrics.StandbyMissesName"/>: <c>found=true</c> means the standby was behind
/// (the 404 a client would have seen), <c>found=false</c> a real 404. A request that already reads the primary (its
/// wait for the standby timed out) has nothing to re-read.
/// </remarks>
internal sealed partial class StandbyMissFallback(
    ReadRoute route,
    Func<DbContext> primary,
    ReadConsistencyMetrics metrics,
    ILogger<StandbyMissFallback> logger)
{
    /// <summary>
    /// The primary's context, which this request reads from now on; null when the request already reads the primary.
    /// </summary>
    internal DbContext? SwitchToPrimary()
    {
        if (route.Source == ReadSource.Primary)
        {
            return null;
        }

        route.ReadFromPrimary();
        return primary();
    }

    /// <summary>Records what the primary answered for a row the standby did not have.</summary>
    internal void Reread(string what, bool found)
    {
        metrics.StandbyMissed(found);
        if (found)
        {
            LogBehind(logger, what);
        }
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "A {What} not found on the standby was found on the primary: the standby is behind.")]
    private static partial void LogBehind(ILogger logger, string what);
}
