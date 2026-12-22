using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Wallet.Application.Sharding;

namespace Wallet.Infrastructure.Sharding;

/// <summary>
/// The shard map's configuration (<c>Wallet:Sharding</c>, docs/design/11-postgres-sharding-plan.md section 3): which
/// physical database holds which virtual shards. Without <see cref="Shards"/> there is one physical shard,
/// <see cref="DefaultShardName"/>, holding all 64 on <c>ConnectionStrings:WalletConnection</c> (and its standby on
/// <c>ConnectionStrings:WalletReadConnection</c>, if set): Wallet as it was before sharding.
/// </summary>
public sealed partial class ShardMapOptions
{
    public const string SectionName = ShardingOptions.SectionName;

    /// <summary>The name of the one physical shard of an unsharded deployment (the <c>wallet</c> database).</summary>
    public const string DefaultShardName = "wallet";

    /// <summary>The map's version: bumped by every change of the map (S3's flips), logged at start.</summary>
    public int Version { get; set; } = 1;

    /// <summary>The physical shards, in order. Every virtual shard 0–63 must be on exactly one.</summary>
    public List<ShardDefinition> Shards { get; set; } = [];

    /// <summary>
    /// The shard that holds the rows created before sharding (ids without a shard inside them): the first shard when
    /// not set. All of them stay there until S3 moves a virtual shard away.
    /// </summary>
    public string? LegacyShard { get; set; }

    [GeneratedRegex(@"\A[a-z0-9_]{1,40}\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    internal static partial Regex ShardName();
}

/// <summary>One physical shard of <see cref="ShardMapOptions"/>.</summary>
public sealed class ShardDefinition
{
    /// <summary>Lower-case letters, digits and <c>_</c> (1 to 40): it appears in <c>X-Read-After</c>, logs and metrics.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The virtual shards it holds: numbers and ranges, comma separated (<c>0-31</c>, <c>0-15,48-63</c>).</summary>
    public string VShards { get; set; } = string.Empty;

    /// <summary>The connection string, or (<see cref="ConnectionStringName"/>) the name of one under <c>ConnectionStrings</c>.</summary>
    public string? ConnectionString { get; set; }

    public string? ConnectionStringName { get; set; }

    /// <summary>Its standby (the queries read it); none: the queries read the shard's primary.</summary>
    public string? ReadConnectionString { get; set; }

    public string? ReadConnectionStringName { get; set; }
}

/// <summary>A physical shard: one PostgreSQL database (through PgBouncer) with its own outbox, inbox and standby.</summary>
/// <param name="Name">Its name in the map.</param>
/// <param name="Index">Its position in the map (0 for the first).</param>
/// <param name="ConnectionString">The primary; null only in tests that wire the store by hand.</param>
/// <param name="ReadConnectionString">Its standby, or null when the queries read the primary.</param>
public sealed record PhysicalShard(string Name, int Index, string? ConnectionString, string? ReadConnectionString)
{
    /// <summary>What the queries read: the standby, else the primary.</summary>
    public string? QueryConnectionString => ReadConnectionString ?? ConnectionString;
}

/// <summary>
/// The shard map: virtual shard → physical shard (<see cref="ShardMapOptions"/>), read once at start. 64 virtual
/// shards are fixed forever; resharding (S3) only moves them between physical shards, by a new map.
/// </summary>
public sealed class ShardMap : IShardTopology
{
    private readonly PhysicalShard[] _byVirtualShard;

    private ShardMap(int version, IReadOnlyList<PhysicalShard> shards, PhysicalShard[] byVirtualShard, PhysicalShard legacy)
    {
        Version = version;
        Shards = shards;
        _byVirtualShard = byVirtualShard;
        Legacy = legacy;
    }

    public int Version { get; }

    /// <summary>Every physical shard, in map order. Relays, sweeps and migrations run once per entry.</summary>
    public IReadOnlyList<PhysicalShard> Shards { get; }

    /// <summary>The shard of the rows made before sharding, and of a scope nothing routed.</summary>
    public PhysicalShard Legacy { get; }

    /// <summary>The physical shard that holds <paramref name="shard"/>.</summary>
    public PhysicalShard this[VirtualShard shard] => _byVirtualShard[shard.Value];

    /// <summary>The physical shard of a customer.</summary>
    public PhysicalShard OfCustomer(Guid customerId) => this[VirtualShard.Of(customerId)];

    public bool ShareAPhysicalShard(Guid customerId, Guid otherCustomerId) =>
        ReferenceEquals(OfCustomer(customerId), OfCustomer(otherCustomerId));

    /// <summary>The shard named <paramref name="name"/>; null when the map has none of that name.</summary>
    public PhysicalShard? Find(string name) => Shards.FirstOrDefault(shard => shard.Name == name);

    /// <summary>One physical shard holding all 64 (an unsharded deployment, or a test that wires the store by hand).</summary>
    public static ShardMap OneShard(string? connectionString, string? readConnectionString = null) =>
        Create(1, [new ShardDefinition
        {
            Name = ShardMapOptions.DefaultShardName,
            VShards = $"0-{VirtualShard.Count - 1}",
            ConnectionString = connectionString,
            ReadConnectionString = readConnectionString,
        }], null, null);

    /// <summary>The map of <c>Wallet:Sharding</c>, connection strings resolved from <c>ConnectionStrings</c>.</summary>
    /// <exception cref="InvalidOperationException">The map is not valid (a virtual shard on none or on two, a bad name, a missing connection).</exception>
    public static ShardMap FromConfiguration(IConfiguration configuration, string defaultConnectionName, string defaultReadConnectionName)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var options = configuration.GetSection(ShardMapOptions.SectionName).Get<ShardMapOptions>() ?? new ShardMapOptions();
        var definitions = options.Shards.Count > 0
            ? options.Shards
            : [new ShardDefinition
            {
                Name = ShardMapOptions.DefaultShardName,
                VShards = $"0-{VirtualShard.Count - 1}",
                ConnectionStringName = defaultConnectionName,
                ReadConnectionStringName = defaultReadConnectionName,
            }];
        return Create(options.Version, definitions, options.LegacyShard, configuration);
    }

    private static ShardMap Create(int version, IReadOnlyList<ShardDefinition> definitions, string? legacyName, IConfiguration? configuration)
    {
        var shards = new List<PhysicalShard>();
        var byVirtualShard = new PhysicalShard?[VirtualShard.Count];
        foreach (var definition in definitions)
        {
            if (!ShardMapOptions.ShardName().IsMatch(definition.Name ?? string.Empty))
            {
                throw Invalid($"shard name '{definition.Name}' must be 1 to 40 of a-z, 0-9 and _");
            }

            if (shards.Any(shard => shard.Name == definition.Name))
            {
                throw Invalid($"shard '{definition.Name}' is listed twice");
            }

            var write = Resolve(configuration, definition.ConnectionString, definition.ConnectionStringName);
            if (configuration is not null && string.IsNullOrWhiteSpace(write))
            {
                throw Invalid($"shard '{definition.Name}' has no connection string");
            }

            var read = Resolve(configuration, definition.ReadConnectionString, definition.ReadConnectionStringName);
            var shard = new PhysicalShard(
                definition.Name!, shards.Count, write, string.IsNullOrWhiteSpace(read) || read == write ? null : read);
            shards.Add(shard);

            foreach (var virtualShard in ParseRanges(definition.Name!, definition.VShards))
            {
                if (byVirtualShard[virtualShard] is { } other)
                {
                    throw Invalid($"virtual shard {virtualShard} is on both '{other.Name}' and '{shard.Name}'");
                }

                byVirtualShard[virtualShard] = shard;
            }
        }

        var missing = Enumerable.Range(0, VirtualShard.Count).Where(index => byVirtualShard[index] is null).ToList();
        if (missing.Count > 0)
        {
            throw Invalid($"virtual shards {string.Join(",", missing)} are on no shard");
        }

        var legacy = legacyName is null ? shards[0] : shards.FirstOrDefault(shard => shard.Name == legacyName)
            ?? throw Invalid($"the legacy shard '{legacyName}' is not in the map");
        return new ShardMap(version, shards, byVirtualShard!, legacy);
    }

    private static string? Resolve(IConfiguration? configuration, string? value, string? name) =>
        !string.IsNullOrWhiteSpace(value) ? value
        : name is not null && configuration is not null ? configuration.GetConnectionString(name)
        : null;

    private static IEnumerable<int> ParseRanges(string shardName, string? ranges)
    {
        foreach (var part in (ranges ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var bounds = part.Split('-', StringSplitOptions.TrimEntries);
            if (bounds.Length is < 1 or > 2
                || !int.TryParse(bounds[0], NumberStyles.None, CultureInfo.InvariantCulture, out var from)
                || !int.TryParse(bounds[^1], NumberStyles.None, CultureInfo.InvariantCulture, out var to)
                || from > to || to >= VirtualShard.Count)
            {
                throw Invalid($"shard '{shardName}': '{part}' is not a virtual shard or range of 0-{VirtualShard.Count - 1}");
            }

            for (var index = from; index <= to; index++)
            {
                yield return index;
            }
        }
    }

    private static InvalidOperationException Invalid(string reason) => new($"Wallet:Sharding is not a valid shard map: {reason}.");
}
