namespace Gateway.API.Edge;

/// <summary>Per-client rate limiting (configuration section <c>RateLimiting</c>): a token bucket per client.</summary>
public sealed class RateLimitingOptions
{
    public const string SectionName = "RateLimiting";

    /// <summary>Limits proxied requests. The gateway's health endpoints are never limited.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Bucket size: the burst a client may send at once.</summary>
    public int TokenLimit { get; set; } = 100;

    /// <summary>Tokens added back every <see cref="ReplenishmentPeriod"/>: the sustained rate.</summary>
    public int TokensPerPeriod { get; set; } = 50;

    public TimeSpan ReplenishmentPeriod { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Requests that wait for a token instead of getting <c>429</c> at once. 0: none wait.</summary>
    public int QueueLimit { get; set; }
}

/// <summary>Request limits (configuration section <c>Limits</c>).</summary>
public sealed class RequestLimitsOptions
{
    public const string SectionName = "Limits";

    /// <summary>
    /// Largest request body in bytes; bigger ones get <c>413</c> before they reach a service. 1 MiB by default: the
    /// APIs take small JSON bodies, and documents go from the client straight to object storage (presigned URLs).
    /// </summary>
    public long MaxRequestBodySize { get; set; } = 1024 * 1024;
}

/// <summary>Browser access (configuration section <c>Cors</c>).</summary>
public sealed class GatewayCorsOptions
{
    public const string SectionName = "Cors";

    /// <summary>Origins allowed to call the gateway from a browser (the web client). Empty: no CORS headers at all.</summary>
    public string[] AllowedOrigins { get; set; } = [];
}

/// <summary>Honouring <c>X-Forwarded-*</c> from a proxy in front of the gateway (configuration section <c>ForwardedHeaders</c>).</summary>
public sealed class GatewayForwardedHeadersOptions
{
    public const string SectionName = "ForwardedHeaders";

    /// <summary>
    /// Off by default: the gateway is the edge and overwrites any <c>X-Forwarded-*</c> a client sends. Turn it on only
    /// behind a TLS terminator or load balancer, and list it in <see cref="KnownProxies"/> or <see cref="KnownNetworks"/>.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>Addresses of the proxies whose <c>X-Forwarded-For</c> and <c>-Proto</c> are trusted.</summary>
    public string[] KnownProxies { get; set; } = [];

    /// <summary>Networks (CIDR, e.g. <c>10.0.0.0/8</c>) whose proxies are trusted.</summary>
    public string[] KnownNetworks { get; set; } = [];
}
