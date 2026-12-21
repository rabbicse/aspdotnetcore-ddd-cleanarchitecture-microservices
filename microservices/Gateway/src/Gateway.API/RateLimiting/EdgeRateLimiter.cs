using System.Diagnostics;
using System.Threading.RateLimiting;
using Gateway.API.Edge;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Gateway.API.RateLimiting;

/// <summary>
/// The global limiter (<see cref="RateLimiterOptions.GlobalLimiter"/>): flood guard per address (in memory), the
/// normal tier per client (shared store) and concurrent requests per client (in memory), in that order; the WebSocket
/// route skips the concurrency limit (its policy caps sockets instead) and the health endpoints skip everything.
/// </summary>
/// <remarks>
/// The rate-limiting middleware first calls the synchronous <c>AttemptAcquire</c> and, when that fails, the async
/// <c>AcquireAsync</c> on every limiter again. The shared store needs a network call, so <c>AttemptAcquire</c> answers
/// "not yet" without touching any bucket (<see cref="EdgeLease.Deferred"/>) and all the counting happens once, in
/// <c>AcquireAsync</c>.
/// </remarks>
public sealed class EdgeRateLimiter : PartitionedRateLimiter<HttpContext>
{
    private readonly RateLimitingOptions _options;
    private readonly ITokenBucketStore _store;
    private readonly PartitionedRateLimiter<string> _floodGuard;
    private readonly PartitionedRateLimiter<string> _concurrency;

    public EdgeRateLimiter(IOptions<RateLimitingOptions> options, ITokenBucketStore store)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
        _store = store;
        var flood = _options.FloodGuard;
        _floodGuard = PartitionedRateLimiter.Create<string, string>(address => !flood.Enabled
            ? RateLimitPartition.GetNoLimiter(address)
            : RateLimitPartition.GetTokenBucketLimiter(address, _ => new TokenBucketRateLimiterOptions
            {
                TokenLimit = flood.TokenLimit,
                TokensPerPeriod = flood.TokensPerPeriod,
                ReplenishmentPeriod = flood.ReplenishmentPeriod,
                QueueLimit = 0,
                AutoReplenishment = true,
            }));
        var concurrent = _options.ConcurrentRequestsPerClient;
        _concurrency = PartitionedRateLimiter.Create<string, string>(client => concurrent <= 0
            ? RateLimitPartition.GetNoLimiter(client)
            : RateLimitPartition.GetConcurrencyLimiter(client, _ => new ConcurrencyLimiterOptions { PermitLimit = concurrent, QueueLimit = 0 }));
    }

    public override RateLimiterStatistics? GetStatistics(HttpContext resource) => null;

    protected override RateLimitLease AttemptAcquireCore(HttpContext resource, int permitCount) =>
        IsExempt(resource) ? EdgeLease.Granted : EdgeLease.Deferred;

    protected override async ValueTask<RateLimitLease> AcquireAsyncCore(HttpContext resource, int permitCount, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(resource);
        if (IsExempt(resource))
        {
            return EdgeLease.Granted;
        }

        var address = ClientIdentity.Address(resource);
        using (var flood = _floodGuard.AttemptAcquire(address))
        {
            if (!flood.IsAcquired)
            {
                return EdgeLease.Rejected(flood.TryGetMetadata(MetadataName.RetryAfter, out var floodRetry) ? floodRetry : TimeSpan.FromSeconds(1));
            }
        }

        var client = ClientIdentity.Key(resource);
        var decision = await _store.TakeAsync(RateLimitTiers.Normal, client, _options.Normal, cancellationToken).ConfigureAwait(false);
        if (!decision.Acquired)
        {
            return EdgeLease.Rejected(decision.RetryAfter);
        }

        if (IsWebSocketRoute(resource))
        {
            return EdgeLease.Granted;
        }

        var permit = _concurrency.AttemptAcquire(client);
        if (!permit.IsAcquired)
        {
            permit.Dispose();
            return EdgeLease.Rejected(TimeSpan.FromSeconds(1));
        }

        return EdgeLease.Holding(permit);
    }

    private bool IsExempt(HttpContext context) => !_options.Enabled || ClientIdentity.IsGatewayHealth(context.Request);

    /// <summary>The routes whose policy is <c>sockets</c>: their own limit counts open sockets.</summary>
    private static bool IsWebSocketRoute(HttpContext context) =>
        string.Equals(context.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName,
            RateLimitTiers.SocketsPolicy, StringComparison.Ordinal);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _floodGuard.Dispose();
            _concurrency.Dispose();
        }

        base.Dispose(disposing);
    }
}

/// <summary>Tier and policy names.</summary>
public static class RateLimitTiers
{
    public const string Normal = "normal";
    public const string Strict = "strict";

    /// <summary>Route policy (<c>RateLimiterPolicy</c>) for money-moving requests.</summary>
    public const string StrictPolicy = "strict";

    /// <summary>Route policy for the WebSocket route: open sockets per client.</summary>
    public const string SocketsPolicy = "sockets";
}

/// <summary>
/// Route policy <c>strict</c>: one more shared token bucket per client, much smaller than the normal tier, for the
/// money-moving routes. The global limiter's normal tier and flood guard still apply first.
/// </summary>
public sealed class StrictRateLimiterPolicy(IOptions<RateLimitingOptions> options, ITokenBucketStore store) : IRateLimiterPolicy<string>
{
    public Func<OnRejectedContext, CancellationToken, ValueTask>? OnRejected => null; // the global problem body

    public RateLimitPartition<string> GetPartition(HttpContext httpContext)
    {
        if (!options.Value.Enabled)
        {
            return RateLimitPartition.GetNoLimiter("off");
        }

        return RateLimitPartition.Get(ClientIdentity.Key(httpContext),
            client => new StoreTierLimiter(store, RateLimitTiers.Strict, client, options.Value.Strict));
    }
}

/// <summary>Route policy <c>sockets</c>: concurrent requests (open WebSockets) per client and replica.</summary>
public sealed class SocketsRateLimiterPolicy(IOptions<RateLimitingOptions> options) : IRateLimiterPolicy<string>
{
    public Func<OnRejectedContext, CancellationToken, ValueTask>? OnRejected => null;

    public RateLimitPartition<string> GetPartition(HttpContext httpContext)
    {
        var limit = options.Value.WebSocketsPerClient;
        if (!options.Value.Enabled || limit <= 0)
        {
            return RateLimitPartition.GetNoLimiter("off");
        }

        return RateLimitPartition.GetConcurrencyLimiter(ClientIdentity.Key(httpContext),
            _ => new ConcurrencyLimiterOptions { PermitLimit = limit, QueueLimit = 0 });
    }
}

/// <summary>One client's bucket of one tier in the shared store (see <see cref="EdgeRateLimiter"/> on Deferred).</summary>
internal sealed class StoreTierLimiter(ITokenBucketStore store, string tier, string client, RateLimitingOptions.BucketOptions limits) : RateLimiter
{
    private long _lastUsed = Stopwatch.GetTimestamp();

    public override TimeSpan? IdleDuration => Stopwatch.GetElapsedTime(Volatile.Read(ref _lastUsed));

    public override RateLimiterStatistics? GetStatistics() => null;

    protected override RateLimitLease AttemptAcquireCore(int permitCount) => EdgeLease.Deferred;

    protected override async ValueTask<RateLimitLease> AcquireAsyncCore(int permitCount, CancellationToken cancellationToken)
    {
        Volatile.Write(ref _lastUsed, Stopwatch.GetTimestamp());
        var decision = await store.TakeAsync(tier, client, limits, cancellationToken).ConfigureAwait(false);
        return decision.Acquired ? EdgeLease.Granted : EdgeLease.Rejected(decision.RetryAfter);
    }
}

/// <summary>Leases of the edge limiters, with <c>Retry-After</c> metadata on a refusal.</summary>
internal sealed class EdgeLease : RateLimitLease
{
    private static readonly string[] RetryAfterNames = [MetadataName.RetryAfter.Name];

    private readonly TimeSpan? _retryAfter;
    private readonly RateLimitLease? _held;

    private EdgeLease(bool acquired, TimeSpan? retryAfter, RateLimitLease? held)
    {
        IsAcquired = acquired;
        _retryAfter = retryAfter;
        _held = held;
    }

    public static EdgeLease Granted { get; } = new(true, null, null);

    /// <summary>Not decided by the synchronous attempt; the middleware goes on to <c>AcquireAsync</c>.</summary>
    public static EdgeLease Deferred { get; } = new(false, null, null);

    public static EdgeLease Rejected(TimeSpan retryAfter) => new(false, retryAfter < TimeSpan.Zero ? TimeSpan.Zero : retryAfter, null);

    public static EdgeLease Holding(RateLimitLease held) => new(true, null, held);

    public override bool IsAcquired { get; }

    public override IEnumerable<string> MetadataNames => _retryAfter is null ? [] : RetryAfterNames;

    public override bool TryGetMetadata(string metadataName, out object? metadata)
    {
        if (_retryAfter is { } retryAfter && metadataName == MetadataName.RetryAfter.Name)
        {
            metadata = retryAfter;
            return true;
        }

        metadata = null;
        return false;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _held?.Dispose();
        }

        base.Dispose(disposing);
    }
}
