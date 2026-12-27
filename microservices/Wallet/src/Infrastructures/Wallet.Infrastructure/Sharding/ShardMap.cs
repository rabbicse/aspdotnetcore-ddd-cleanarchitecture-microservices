using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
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

    /// <summary>
    /// The map's version: bumped by every change of the map. With the catalog (S3) this is only the version of the
    /// map the catalog is seeded with; <c>wallet-reshard</c> bumps the catalog's.
    /// </summary>
    public int Version { get; set; } = 1;

    /// <summary>The physical shards, in order. Every virtual shard 0–63 must be on exactly one.</summary>
    public List<ShardDefinition> Shards { get; set; } = [];

    /// <summary>
    /// The shard that holds the rows created before sharding (ids without a shard inside them): the first shard when
    /// not set. All of them stay there until S3 moves a virtual shard away.
    /// </summary>
    public string? LegacyShard { get; set; }

    /// <summary>The shard map catalog (S3): where the live map is kept, so every replica follows <c>wallet-reshard</c>.</summary>
    public ShardCatalogOptions Catalog { get; set; } = new();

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

    /// <summary>
    /// A direct connection to the shard's PostgreSQL server (not PgBouncer), as the <em>other</em> server sees it: what
    /// a move's subscription on the target uses to stream from this shard (<c>wallet-reshard</c>, S3). Only the tool
    /// reads it; without it this shard cannot be the source of a move.
    /// </summary>
    public string? ReplicationConnectionString { get; set; }

    public string? ReplicationConnectionStringName { get; set; }
}

/// <summary>
/// <c>Wallet:Sharding:Catalog</c>: the live shard map in the legacy shard's database (tables <c>shard_maps</c>,
/// <c>shard_map_acks</c>, <c>legacy_ids</c>), polled by every Wallet process (docs/design/11-postgres-sharding-plan.md,
/// section 6). Off: the configured map is used as it is, and ids from before sharding stay on the legacy shard.
/// </summary>
public sealed class ShardCatalogOptions
{
    /// <summary>On by default; the in-process tests (SQLite) turn it off.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>How often a process reads the map (and reports the version it uses).</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>How long a consumed message for a frozen virtual shard waits for the move before it fails (and is retried).</summary>
    public TimeSpan FrozenWait { get; set; } = TimeSpan.FromMinutes(1);
}

/// <summary>A physical shard: one PostgreSQL database (through PgBouncer) with its own outbox, inbox and standby.</summary>
/// <param name="Name">Its name in the map.</param>
/// <param name="Index">Its position in the map (0 for the first).</param>
/// <param name="ConnectionString">The primary; null only in tests that wire the store by hand.</param>
/// <param name="ReadConnectionString">Its standby, or null when the queries read the primary.</param>
/// <param name="ReplicationConnectionString">A direct connection to its server for a move's subscription (S3), if any.</param>
public sealed record PhysicalShard(
    string Name, int Index, string? ConnectionString, string? ReadConnectionString, string? ReplicationConnectionString = null)
{
    /// <summary>What the queries read: the standby, else the primary.</summary>
    public string? QueryConnectionString => ReadConnectionString ?? ConnectionString;
}

/// <summary>
/// The shard map: virtual shard → physical shard, and which virtual shards are frozen for a move. An immutable
/// snapshot: <see cref="ShardMapSource"/> holds the current one and swaps it when the catalog changes (S3), and a
/// scope (<see cref="ShardSession"/>) keeps the snapshot it was routed with. 64 virtual shards are fixed forever; a
/// move changes only the map. The physical shards (their connections) come from the configuration and are the same
/// objects in every snapshot.
/// </summary>
public sealed class ShardMap : IShardTopology
{
    private readonly PhysicalShard[] _byVirtualShard;
    private readonly bool[] _frozen;
    private readonly Dictionary<string, short[]?> _owned;

    private ShardMap(int version, IReadOnlyList<PhysicalShard> shards, PhysicalShard[] byVirtualShard, bool[] frozen, PhysicalShard legacy)
    {
        Version = version;
        Shards = shards;
        _byVirtualShard = byVirtualShard;
        _frozen = frozen;
        Legacy = legacy;
        _owned = shards.ToDictionary(
            shard => shard.Name,
            shard =>
            {
                var owned = Enumerable.Range(0, VirtualShard.Count).Where(index => ReferenceEquals(byVirtualShard[index], shard))
                    .Select(index => (short)index).ToArray();
                return owned.Length == VirtualShard.Count ? null : owned;
            },
            StringComparer.Ordinal);
    }

    public int Version { get; }

    /// <summary>Every physical shard, in map order. Relays, sweeps and migrations run once per entry.</summary>
    public IReadOnlyList<PhysicalShard> Shards { get; }

    /// <summary>The shard of the rows made before sharding, and of a scope nothing routed. The catalog lives there.</summary>
    public PhysicalShard Legacy { get; }

    /// <summary>The physical shard that holds <paramref name="shard"/>.</summary>
    public PhysicalShard this[VirtualShard shard] => _byVirtualShard[shard.Value];

    /// <summary>The physical shard of a customer.</summary>
    public PhysicalShard OfCustomer(Guid customerId) => this[VirtualShard.Of(customerId)];

    /// <summary>Whether <paramref name="shard"/> is frozen for a move: readable, but nothing may change it.</summary>
    public bool IsFrozen(VirtualShard shard) => _frozen[shard.Value];

    /// <summary>Whether any virtual shard is frozen.</summary>
    public bool AnyFrozen => Array.IndexOf(_frozen, true) >= 0;

    /// <summary>
    /// Both customers on one physical shard and neither frozen: one transaction may post both (the fast path).
    /// </summary>
    public bool ShareAPhysicalShard(Guid customerId, Guid otherCustomerId)
    {
        var one = VirtualShard.Of(customerId);
        var other = VirtualShard.Of(otherCustomerId);
        return ReferenceEquals(this[one], this[other]) && !IsFrozen(one) && !IsFrozen(other);
    }

    /// <summary>
    /// The virtual shards <paramref name="shard"/> holds, or null when it holds all 64. A scope on that shard sees only
    /// their rows (a move leaves the old copy behind until its cleanup).
    /// </summary>
    public short[]? OwnedBy(PhysicalShard shard)
    {
        ArgumentNullException.ThrowIfNull(shard);
        return _owned.TryGetValue(shard.Name, out var owned) ? owned : [];
    }

    /// <summary>The virtual shards of <paramref name="shard"/>, as ranges (<c>0-31</c>; empty when it holds none).</summary>
    public string RangesOf(PhysicalShard shard)
    {
        ArgumentNullException.ThrowIfNull(shard);
        return Ranges(Enumerable.Range(0, VirtualShard.Count).Where(index => ReferenceEquals(_byVirtualShard[index], shard)));
    }

    /// <summary>The shard named <paramref name="name"/>; null when the map has none of that name.</summary>
    public PhysicalShard? Find(string name) => Shards.FirstOrDefault(shard => shard.Name == name);

    /// <summary>This map as the catalog stores it.</summary>
    public ShardMapDocument ToDocument() => new()
    {
        Shards = Shards.ToDictionary(shard => shard.Name, RangesOf, StringComparer.Ordinal),
        Frozen = Ranges(Enumerable.Range(0, VirtualShard.Count).Where(index => _frozen[index])),
    };

    /// <summary>
    /// The map of <paramref name="document"/> at <paramref name="version"/>, on this map's physical shards (the same
    /// objects, so the connections and the legacy shard stay).
    /// </summary>
    /// <exception cref="InvalidOperationException">The document is not a valid map of these shards.</exception>
    public ShardMap With(int version, ShardMapDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var byVirtualShard = new PhysicalShard?[VirtualShard.Count];
        foreach (var (name, ranges) in document.Shards)
        {
            var shard = Find(name) ?? throw Invalid($"shard '{name}' is not configured");
            foreach (var virtualShard in ParseRanges(name, ranges))
            {
                if (byVirtualShard[virtualShard] is { } other)
                {
                    throw Invalid($"virtual shard {virtualShard} is on both '{other.Name}' and '{shard.Name}'");
                }

                byVirtualShard[virtualShard] = shard;
            }
        }

        EnsureComplete(byVirtualShard);
        var frozen = new bool[VirtualShard.Count];
        foreach (var virtualShard in ParseRanges("frozen", document.Frozen))
        {
            frozen[virtualShard] = true;
        }

        return new ShardMap(version, Shards, byVirtualShard!, frozen, Legacy);
    }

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

    /// <summary>The virtual shards of <paramref name="ranges"/> (<c>0-15,48-63</c>), in order, each once.</summary>
    /// <exception cref="InvalidOperationException">Not numbers and ranges of 0-63.</exception>
    public static IReadOnlyList<int> Parse(string? ranges) => [.. ParseRanges("ranges", ranges).Distinct().Order()];

    /// <summary>Virtual shards as ranges: <c>0-3,7,9-10</c>.</summary>
    public static string Ranges(IEnumerable<int> virtualShards)
    {
        ArgumentNullException.ThrowIfNull(virtualShards);
        var parts = new List<string>();
        int? from = null, to = null;
        foreach (var value in virtualShards.Distinct().Order())
        {
            if (to is { } last && value == last + 1)
            {
                to = value;
                continue;
            }

            Flush();
            from = to = value;
        }

        Flush();
        return string.Join(",", parts);

        void Flush()
        {
            if (from is { } start && to is { } end)
            {
                parts.Add(start == end
                    ? start.ToString(CultureInfo.InvariantCulture)
                    : string.Create(CultureInfo.InvariantCulture, $"{start}-{end}"));
            }
        }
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
            var replication = Resolve(configuration, definition.ReplicationConnectionString, definition.ReplicationConnectionStringName);
            var shard = new PhysicalShard(
                definition.Name!, shards.Count, write, string.IsNullOrWhiteSpace(read) || read == write ? null : read,
                string.IsNullOrWhiteSpace(replication) ? null : replication);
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

        EnsureComplete(byVirtualShard);
        var legacy = legacyName is null ? shards[0] : shards.FirstOrDefault(shard => shard.Name == legacyName)
            ?? throw Invalid($"the legacy shard '{legacyName}' is not in the map");
        return new ShardMap(version, shards, byVirtualShard!, new bool[VirtualShard.Count], legacy);
    }

    private static void EnsureComplete(PhysicalShard?[] byVirtualShard)
    {
        var missing = Enumerable.Range(0, VirtualShard.Count).Where(index => byVirtualShard[index] is null).ToList();
        if (missing.Count > 0)
        {
            throw Invalid($"virtual shards {Ranges(missing)} are on no shard");
        }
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

/// <summary>
/// A shard map as the catalog stores it (<c>shard_maps.document</c>, JSON): the virtual shards of each physical shard
/// by name, and the frozen ones. The version is the row's; the connections stay in the configuration.
/// </summary>
public sealed class ShardMapDocument
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Physical shard name → its virtual shards as ranges (<c>"0-31"</c>; <c>""</c> for none).</summary>
    [JsonPropertyName("shards")]
    public Dictionary<string, string> Shards { get; init; } = new(StringComparer.Ordinal);

    /// <summary>The frozen virtual shards as ranges; empty when none.</summary>
    [JsonPropertyName("frozen")]
    public string Frozen { get; init; } = string.Empty;

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static ShardMapDocument FromJson(string json) =>
        JsonSerializer.Deserialize<ShardMapDocument>(json, Json) ?? throw new InvalidOperationException("Empty shard map document.");

    /// <summary>A copy with <paramref name="virtualShards"/> on <paramref name="shard"/> instead of where they were.</summary>
    public ShardMapDocument Assign(IReadOnlyCollection<int> virtualShards, string shard)
    {
        ArgumentNullException.ThrowIfNull(virtualShards);
        var moving = virtualShards.ToHashSet();
        var shards = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, ranges) in Shards)
        {
            var kept = ShardMap.Parse(ranges).Where(index => !moving.Contains(index));
            shards[name] = ShardMap.Ranges(name == shard ? kept.Concat(moving) : kept);
        }

        if (!shards.ContainsKey(shard))
        {
            shards[shard] = ShardMap.Ranges(moving);
        }

        return new ShardMapDocument { Shards = shards, Frozen = Frozen };
    }

    /// <summary>A copy with <paramref name="virtualShards"/> frozen (<paramref name="frozen"/>) or not.</summary>
    public ShardMapDocument Freeze(IReadOnlyCollection<int> virtualShards, bool frozen)
    {
        ArgumentNullException.ThrowIfNull(virtualShards);
        var set = ShardMap.Parse(Frozen).ToHashSet();
        foreach (var index in virtualShards)
        {
            if (frozen)
            {
                set.Add(index);
            }
            else
            {
                set.Remove(index);
            }
        }

        return new ShardMapDocument { Shards = new Dictionary<string, string>(Shards, StringComparer.Ordinal), Frozen = ShardMap.Ranges(set) };
    }
}
