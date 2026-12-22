using Cassandra;

namespace Wallet.Infrastructure.Activity;

/// <summary>
/// <c>WalletActivity:*</c>: the activity feed on ScyllaDB (docs/wallet/README.md, "Activity feed"). Off by default:
/// without it the API answers 503 on <c>/activity</c> and Wallet.Worker runs no projection. The compose overlay
/// <c>scylla</c> turns it on.
/// </summary>
public sealed class WalletActivityOptions
{
    public const string SectionName = "WalletActivity";

    /// <summary>The default consumer group of the projection (its own offsets; no inbox).</summary>
    public const string DefaultGroupId = "wallet-activity";

    public bool Enabled { get; set; }

    /// <summary>
    /// Nodes to bootstrap from (host names or addresses); the driver discovers the rest of the cluster from them. List
    /// every node, so a restart works while one is down. Empty means <c>localhost</c>.
    /// </summary>
    public string[] ContactPoints { get; set; } = [];

    public int Port { get; set; } = 9042;

    /// <summary>The local datacenter: the load-balancing policy routes only to its nodes, and LOCAL_* consistency counts them.</summary>
    public string LocalDatacenter { get; set; } = "datacenter1";

    /// <summary>The keyspace (created by <c>scylla-init</c>, devops/scylla/wallet-activity.cql).</summary>
    public string Keyspace { get; set; } = "wallet_activity";

    /// <summary>Optional credentials (PasswordAuthenticator); the dev image runs without authentication.</summary>
    public string? Username { get; set; }

    public string? Password { get; set; }

    /// <summary>
    /// Consistency of reads and writes. LOCAL_QUORUM: with RF 3 one node can be down and every read still sees every
    /// acknowledged write; with RF 1 (one node) it is that node.
    /// </summary>
    public ConsistencyLevel Consistency { get; set; } = ConsistencyLevel.LocalQuorum;

    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Client-side timeout of one request on one node (then the retry policy decides).</summary>
    public TimeSpan ReadTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// A read or write (all of them are idempotent) not answered after this is also sent to the next replica; the first
    /// answer wins. Zero turns speculative execution off.
    /// </summary>
    public TimeSpan SpeculativeDelay { get; set; } = TimeSpan.FromMilliseconds(250);

    public int SpeculativeExecutions { get; set; } = 1;

    public WalletActivityConsumerOptions Consumer { get; set; } = new();

    public IReadOnlyList<string> ContactPointsOrDefault() => ContactPoints.Length == 0 ? ["localhost"] : ContactPoints;
}

/// <summary><c>WalletActivity:Consumer:*</c>: Wallet.Worker's projection consumer on <c>wallet.events</c>.</summary>
public sealed class WalletActivityConsumerOptions
{
    /// <summary>Its own group, so it reads <c>wallet.events</c> independently of Notification and Accounting.</summary>
    public string GroupId { get; set; } = WalletActivityOptions.DefaultGroupId;

    /// <summary>Attempts of an event that fails for another reason than the store being down, then <c>wallet.dlq</c>.</summary>
    public int MaxAttempts { get; set; } = 5;

    /// <summary>First wait when the store is down; doubles up to <see cref="MaxUnavailableBackoff"/>, never gives up.</summary>
    public TimeSpan UnavailableBackoff { get; set; } = TimeSpan.FromSeconds(1);

    public TimeSpan MaxUnavailableBackoff { get; set; } = TimeSpan.FromSeconds(30);
}
