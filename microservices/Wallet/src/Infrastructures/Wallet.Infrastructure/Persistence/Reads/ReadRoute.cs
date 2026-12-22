using Wallet.Infrastructure.Sharding;

namespace Wallet.Infrastructure.Persistence.Reads;

/// <summary>Where a request's queries read.</summary>
public enum ReadSource
{
    /// <summary>The read connection: the standby when one is configured (else the primary).</summary>
    Replica,

    /// <summary>The write connection, because the standby had not replayed the request's position in time.</summary>
    Primary,
}

/// <summary>
/// The current request's <see cref="ReadSource"/> (scoped). <see cref="ReadAfterWriteRouter"/> sets it before the
/// handler runs; <see cref="WalletReadStore"/> reads it at its first query.
/// </summary>
public sealed class ReadRoute
{
    public ReadSource Source { get; private set; } = ReadSource.Replica;

    public void ReadFromPrimary() => Source = ReadSource.Primary;
}

/// <summary>
/// The read connections: per physical shard, its standby (<c>ConnectionStrings:WalletReadConnection</c> for an
/// unsharded deployment), if any. Without one, queries read the write connection and there is nothing to wait for.
/// </summary>
public sealed class ReadReplica
{
    private readonly ShardMap? _shards;

    /// <summary>One database (no shard map): <paramref name="connectionString"/> is its standby, if any.</summary>
    public ReadReplica(string? connectionString) =>
        ConnectionString = string.IsNullOrWhiteSpace(connectionString) ? null : connectionString;

    private ReadReplica(ShardMap shards)
    {
        _shards = shards;
        ConnectionString = shards.Legacy.ReadConnectionString;
    }

    /// <summary>The standbys of the shard map's physical shards.</summary>
    public static ReadReplica ForShards(ShardMap shards)
    {
        ArgumentNullException.ThrowIfNull(shards);
        return new ReadReplica(shards);
    }

    /// <summary>The first (or only) shard's standby.</summary>
    public string? ConnectionString { get; }

    /// <summary>Whether any shard has a standby the queries read.</summary>
    public bool IsConfigured => _shards?.Shards.Any(shard => shard.ReadConnectionString is not null) ?? ConnectionString is not null;

    /// <summary>
    /// The standby of the shard named <paramref name="shard"/> (null: the first shard, for a token without one), and
    /// whether the map knows that shard at all.
    /// </summary>
    public bool TryGet(string? shard, out string? connectionString)
    {
        if (_shards is null || shard is null)
        {
            connectionString = ConnectionString;
            return shard is null || shard == ShardMapOptions.DefaultShardName;
        }

        var found = _shards.Find(shard);
        connectionString = found?.ReadConnectionString;
        return found is not null;
    }
}
