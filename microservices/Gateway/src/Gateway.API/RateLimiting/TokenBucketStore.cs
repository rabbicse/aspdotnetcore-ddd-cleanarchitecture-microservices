using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Gateway.API.RateLimiting;

/// <summary>The outcome of taking one token: granted, or refused with the time until one is back.</summary>
public readonly record struct BucketDecision(bool Acquired, TimeSpan RetryAfter);

/// <summary>Token buckets every gateway replica shares.</summary>
public interface ITokenBucketStore
{
    ValueTask<BucketDecision> TakeAsync(string tier, string client, RateLimitingOptions.BucketOptions limits, CancellationToken cancellationToken);
}

/// <summary>
/// Token buckets in Redis/Valkey, one hash per tier and client, refilled continuously by one Lua script (the clock is
/// the server's <c>TIME</c>, so replicas with skewed clocks still agree). When Redis is not configured, every decision
/// is local; when it is configured but unreachable, slow or failing, the decision falls back to a local bucket holding
/// <c>limit / ExpectedReplicas</c>, the transition is logged once and every fallback decision is counted
/// (<c>gateway.rate_limit.fallback_decisions</c>), and Redis is tried again after <c>Redis:RetryAfterFailure</c>. It
/// never fails open.
/// </summary>
public sealed partial class TokenBucketStore : ITokenBucketStore, IAsyncDisposable
{
    public const string MeterName = "Gateway.RateLimiting";

    /// <summary>KEYS[1] the bucket; ARGV capacity, tokens per period, period (ms), tokens wanted. Returns {granted, retry-after ms}.</summary>
    internal const string Script = """
        local capacity = tonumber(ARGV[1])
        local refill = tonumber(ARGV[2])
        local period = tonumber(ARGV[3])
        local wanted = tonumber(ARGV[4])
        local time = redis.call('TIME')
        local now = tonumber(time[1]) * 1000 + math.floor(tonumber(time[2]) / 1000)
        local state = redis.call('HMGET', KEYS[1], 'tokens', 'ts')
        local tokens = tonumber(state[1])
        local ts = tonumber(state[2])
        if tokens == nil or ts == nil then
          tokens = capacity
          ts = now
        end
        if now > ts then
          tokens = math.min(capacity, tokens + (now - ts) * refill / period)
          ts = now
        end
        local granted = 0
        local retry = 0
        if tokens >= wanted then
          tokens = tokens - wanted
          granted = 1
        else
          retry = math.ceil((wanted - tokens) * period / refill)
        end
        redis.call('HSET', KEYS[1], 'tokens', tostring(tokens), 'ts', tostring(ts))
        redis.call('PEXPIRE', KEYS[1], math.ceil(capacity * period / refill) + 1000)
        return { granted, retry }
        """;

    private readonly RateLimitingOptions _options;
    private readonly ILogger<TokenBucketStore> _logger;
    private readonly Task<ConnectionMultiplexer>? _connecting;
    private readonly ConcurrentDictionary<string, PartitionedRateLimiter<string>> _local = new(StringComparer.Ordinal);
    private readonly Counter<long> _fallbacks;
    private long _redisBlockedUntil; // Stopwatch timestamp; 0: Redis may be tried
    private int _degraded;

    public TokenBucketStore(IOptions<RateLimitingOptions> options, ILogger<TokenBucketStore> logger, IMeterFactory meters)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(meters);
        _options = options.Value;
        _logger = logger;

        var meter = meters.Create(MeterName);
        _fallbacks = meter.CreateCounter<long>(
            "gateway.rate_limit.fallback_decisions", unit: "{decision}",
            description: "Rate-limit decisions made locally because the shared Redis store was unreachable or failing.");
        meter.CreateObservableGauge(
            "gateway.rate_limit.shared_store_available", () => IsDegraded ? 0 : 1,
            description: "1 while rate limits are shared through Redis (or none is configured), 0 while they fall back to local limits.");

        if (!string.IsNullOrWhiteSpace(_options.Redis.Configuration))
        {
            var configuration = ConfigurationOptions.Parse(_options.Redis.Configuration);
            configuration.AbortOnConnectFail = false;
            var timeout = (int)Math.Max(1, _options.Redis.Timeout.TotalMilliseconds);
            configuration.AsyncTimeout = timeout;
            configuration.SyncTimeout = timeout;
            configuration.ConnectTimeout = Math.Min(configuration.ConnectTimeout, 2000);
            configuration.ClientName = "gateway-rate-limits";
            _connecting = ConnectionMultiplexer.ConnectAsync(configuration);
            _connecting.ContinueWith(task => _ = task.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        }
    }

    /// <summary>True while decisions are local because the configured Redis is unreachable or failing.</summary>
    public bool IsDegraded => Volatile.Read(ref _degraded) == 1;

    /// <summary>Whether a shared store is configured at all.</summary>
    public bool IsShared => _connecting is not null;

    public async ValueTask<BucketDecision> TakeAsync(string tier, string client, RateLimitingOptions.BucketOptions limits, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(limits);
        if (_connecting is null)
        {
            return TakeLocal(tier, client, limits);
        }

        if (TryGetDatabase() is { } database)
        {
            try
            {
                var result = (RedisResult[]?)await database.ScriptEvaluateAsync(
                    Script,
                    [new RedisKey(_options.Redis.KeyPrefix + tier + ":" + client)],
                    [
                        limits.TokenLimit,
                        limits.TokensPerPeriod,
                        (long)Math.Max(1, limits.ReplenishmentPeriod.TotalMilliseconds),
                        1,
                    ]).ConfigureAwait(false);
                if (result is { Length: 2 })
                {
                    MarkHealthy();
                    return new BucketDecision((long)result[0] == 1, TimeSpan.FromMilliseconds((long)result[1]));
                }

                MarkDegraded(new InvalidOperationException("The rate-limit script returned an unexpected result."));
            }
            catch (Exception ex) when (ex is RedisException or TimeoutException or ObjectDisposedException or InvalidCastException)
            {
                MarkDegraded(ex);
            }
        }
        else
        {
            // Not connected (yet), or still in the pause after a failure: decide locally, without extending the pause.
            MarkDegraded(null, pause: false);
        }

        _fallbacks.Add(1, new KeyValuePair<string, object?>("tier", tier));
        return TakeLocal(tier, client, limits);
    }

    private IDatabase? TryGetDatabase()
    {
        if (Stopwatch.GetTimestamp() < Volatile.Read(ref _redisBlockedUntil))
        {
            return null;
        }

        // Never wait for the connection: until it is up, decisions are local.
        return _connecting is { IsCompletedSuccessfully: true } connecting && connecting.Result.IsConnected
            ? connecting.Result.GetDatabase()
            : null;
    }

    private BucketDecision TakeLocal(string tier, string client, RateLimitingOptions.BucketOptions limits)
    {
        var limiter = _local.GetOrAdd(tier, _ => CreateLocal(limits));
        using var lease = limiter.AttemptAcquire(client);
        if (lease.IsAcquired)
        {
            return new BucketDecision(true, TimeSpan.Zero);
        }

        return new BucketDecision(false, lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter) ? retryAfter : limits.ReplenishmentPeriod);
    }

    private PartitionedRateLimiter<string> CreateLocal(RateLimitingOptions.BucketOptions limits)
    {
        var replicas = Math.Max(1, _options.ExpectedReplicas);
        var tokenLimit = Math.Max(1, limits.TokenLimit / replicas);
        var tokensPerPeriod = Math.Max(1, limits.TokensPerPeriod / replicas);
        return PartitionedRateLimiter.Create<string, string>(client => RateLimitPartition.GetTokenBucketLimiter(client, _ =>
            new TokenBucketRateLimiterOptions
            {
                TokenLimit = tokenLimit,
                TokensPerPeriod = tokensPerPeriod,
                ReplenishmentPeriod = limits.ReplenishmentPeriod,
                QueueLimit = 0,
                AutoReplenishment = true,
            }));
    }

    /// <summary>The connection's state, for diagnostics.</summary>
    public string ConnectionState => _connecting switch
    {
        null => "not configured",
        { IsCompletedSuccessfully: true } connecting => connecting.Result.IsConnected ? "connected" : "disconnected: " + connecting.Result.GetStatus(),
        { IsFaulted: true } connecting => "failed: " + connecting.Exception?.GetBaseException().Message,
        _ => "connecting",
    };

    /// <summary>The last failure of the shared store (diagnostics; null when it has not failed or was never connected).</summary>
    public Exception? LastFailure { get; private set; }

    private void MarkDegraded(Exception? exception, bool pause = true)
    {
        if (exception is not null)
        {
            LastFailure = exception;
        }

        if (pause)
        {
            Volatile.Write(ref _redisBlockedUntil, Stopwatch.GetTimestamp() + (long)(_options.Redis.RetryAfterFailure.TotalSeconds * Stopwatch.Frequency));
        }

        if (Interlocked.Exchange(ref _degraded, 1) == 0)
        {
            LogDegraded(_logger, Math.Max(1, _options.ExpectedReplicas).ToString(CultureInfo.InvariantCulture), exception);
        }
    }

    private void MarkHealthy()
    {
        if (Interlocked.Exchange(ref _degraded, 0) == 1)
        {
            LogRecovered(_logger);
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var limiter in _local.Values)
        {
            limiter.Dispose();
        }

        if (_connecting is { IsCompletedSuccessfully: true } connecting)
        {
            await connecting.Result.DisposeAsync().ConfigureAwait(false);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "The shared rate-limit store (Redis) is unreachable or failing: limiting locally at 1/{Replicas} of the configured limits until it answers again")]
    private static partial void LogDegraded(ILogger logger, string replicas, Exception? exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "The shared rate-limit store (Redis) answers again: limits are shared by every replica")]
    private static partial void LogRecovered(ILogger logger);
}
