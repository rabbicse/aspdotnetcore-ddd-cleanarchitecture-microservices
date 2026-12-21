namespace Gateway.API.RateLimiting;

/// <summary>
/// Rate limits at the edge (configuration section <c>RateLimiting</c>). In order, per request:
/// <list type="number">
/// <item>a cheap in-memory flood guard per client address and gateway replica (<see cref="FloodGuard"/>);</item>
/// <item>the normal tier: a token bucket per client (verified <c>sub</c>, else address) shared by every replica through
/// Redis/Valkey (the top-level <see cref="TokenLimit"/>, <see cref="TokensPerPeriod"/>, <see cref="ReplenishmentPeriod"/>);</item>
/// <item>concurrent requests per client and replica (<see cref="ConcurrentRequestsPerClient"/>), except on the
/// WebSocket route, which caps open sockets instead (<see cref="WebSocketsPerClient"/>, policy <c>sockets</c>);</item>
/// <item>on routes with <c>RateLimiterPolicy: strict</c> (money-moving POSTs) a second, much smaller shared bucket
/// (<see cref="Strict"/>).</item>
/// </list>
/// </summary>
public sealed class RateLimitingOptions
{
    public const string SectionName = "RateLimiting";

    /// <summary>Limits proxied requests. The gateway's health endpoints are never limited.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Normal tier: bucket size, the burst a client may send at once (all replicas together).</summary>
    public int TokenLimit { get; set; } = 100;

    /// <summary>Normal tier: tokens added back every <see cref="ReplenishmentPeriod"/>, the sustained rate.</summary>
    public int TokensPerPeriod { get; set; } = 50;

    public TimeSpan ReplenishmentPeriod { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>The strict tier for money-moving requests (route policy <c>strict</c>), on top of the normal tier.</summary>
    public BucketOptions Strict { get; set; } = new() { TokenLimit = 20, TokensPerPeriod = 10, ReplenishmentPeriod = TimeSpan.FromMinutes(1) };

    /// <summary>In-memory guard per client address and replica, checked before anything else (no network hop).</summary>
    public FloodGuardOptions FloodGuard { get; set; } = new();

    /// <summary>Requests one client may have in flight on one replica; 0 turns the limit off.</summary>
    public int ConcurrentRequestsPerClient { get; set; } = 32;

    /// <summary>WebSockets one client may hold open on one replica (route policy <c>sockets</c>); 0 turns the cap off.</summary>
    public int WebSocketsPerClient { get; set; } = 10;

    /// <summary>
    /// Gateway replicas sharing the budget. Without Redis (not configured, or unreachable) each replica enforces
    /// <c>limit / ExpectedReplicas</c> locally, so the fleet as a whole stays near the configured limit.
    /// </summary>
    public int ExpectedReplicas { get; set; } = 1;

    public RedisOptions Redis { get; set; } = new();

    public BucketOptions Normal => new() { TokenLimit = TokenLimit, TokensPerPeriod = TokensPerPeriod, ReplenishmentPeriod = ReplenishmentPeriod };

    public sealed class BucketOptions
    {
        public int TokenLimit { get; set; }

        public int TokensPerPeriod { get; set; }

        public TimeSpan ReplenishmentPeriod { get; set; } = TimeSpan.FromSeconds(1);
    }

    public sealed class FloodGuardOptions
    {
        public bool Enabled { get; set; } = true;

        public int TokenLimit { get; set; } = 400;

        public int TokensPerPeriod { get; set; } = 200;

        public TimeSpan ReplenishmentPeriod { get; set; } = TimeSpan.FromSeconds(1);
    }

    public sealed class RedisOptions
    {
        /// <summary>
        /// StackExchange.Redis configuration string (<c>gateway-limits:6379,abortConnect=false</c>). Empty: no shared
        /// store, every replica limits locally (<see cref="ExpectedReplicas"/>).
        /// </summary>
        public string? Configuration { get; set; }

        /// <summary>Prefix of the bucket keys (<c>{prefix}{tier}:{client}</c>).</summary>
        public string KeyPrefix { get; set; } = "gw:rl:";

        /// <summary>How long one bucket call may take before the request is decided locally.</summary>
        public TimeSpan Timeout { get; set; } = TimeSpan.FromMilliseconds(250);

        /// <summary>After a failure, how long requests are decided locally before Redis is tried again.</summary>
        public TimeSpan RetryAfterFailure { get; set; } = TimeSpan.FromSeconds(2);
    }
}
