namespace Gateway.API.Edge;

/// <summary>Request limits (configuration section <c>Limits</c>).</summary>
public sealed class RequestLimitsOptions
{
    public const string SectionName = "Limits";

    /// <summary>
    /// Largest request body in bytes; bigger ones get <c>413</c> before they reach a service. 1 MiB by default: the
    /// APIs take small JSON bodies, and documents go from the client straight to object storage (presigned URLs).
    /// It also bounds the body the gateway buffers to retry a request.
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

/// <summary>
/// Honouring <c>X-Forwarded-For</c> and <c>-Proto</c> from proxies in front of the gateway (configuration section
/// <c>ForwardedHeaders</c>): the web client's server-side proxy, the HAProxy of the scale overlay, a TLS terminator.
/// </summary>
public sealed class GatewayForwardedHeadersOptions
{
    public const string SectionName = "ForwardedHeaders";

    /// <summary>
    /// Off by default: the gateway is the edge and overwrites any <c>X-Forwarded-*</c> a client sends. When on, the
    /// headers are read only from a peer listed in <see cref="KnownProxies"/>, <see cref="KnownNetworks"/> or
    /// <see cref="KnownProxyHosts"/>; from anyone else they are ignored (and still overwritten when forwarded).
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>Addresses of the proxies whose <c>X-Forwarded-For</c> and <c>-Proto</c> are trusted.</summary>
    public string[] KnownProxies { get; set; } = [];

    /// <summary>Networks (CIDR, e.g. <c>10.0.0.0/8</c>) whose proxies are trusted.</summary>
    public string[] KnownNetworks { get; set; } = [];

    /// <summary>
    /// Host names of trusted proxies (compose service names: <c>web</c>, <c>gateway-lb</c>), resolved at start and
    /// every <see cref="HostRefreshPeriod"/>, so a container that restarts with a new address stays trusted. A name
    /// that does not resolve (the service is not running) trusts nothing.
    /// </summary>
    public string[] KnownProxyHosts { get; set; } = [];

    public TimeSpan HostRefreshPeriod { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>How many trusted hops are walked back through <c>X-Forwarded-For</c> at most.</summary>
    public int ForwardLimit { get; set; } = 2;
}

/// <summary>Response headers the gateway adds (configuration section <c>SecurityHeaders</c>).</summary>
public sealed class SecurityHeadersOptions
{
    public const string SectionName = "SecurityHeaders";

    /// <summary>
    /// Adds <c>X-Content-Type-Options: nosniff</c>, <c>Referrer-Policy: no-referrer</c> and, when the service set none,
    /// <c>Cache-Control: no-store</c>; removes <c>Server</c> and <c>X-Powered-By</c>.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// <c>Strict-Transport-Security</c> max-age, sent only on a request that arrived over TLS (directly, or as a trusted
    /// proxy's <c>X-Forwarded-Proto: https</c>). Zero turns HSTS off.
    /// </summary>
    public TimeSpan HstsMaxAge { get; set; } = TimeSpan.FromDays(365);
}

/// <summary>
/// Routes on which the gateway itself refuses a request without an <c>Idempotency-Key</c> (configuration section
/// <c>Idempotency</c>), before anything is forwarded. The services check it again (docs/idempotency.md).
/// </summary>
public sealed class IdempotencyKeyOptions
{
    public const string SectionName = "Idempotency";

    public RequiredKey[] RequiredOn { get; set; } = [];

    /// <summary>One YARP route id and HTTP method whose requests must carry the header.</summary>
    public sealed class RequiredKey
    {
        public string Route { get; set; } = string.Empty;

        public string Method { get; set; } = "POST";
    }
}
