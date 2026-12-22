using Gateway.API.Proxy;
using Gateway.API.RateLimiting;

namespace Gateway.API.Edge;

/// <summary>
/// The edge concerns in front of the proxy: client identity behind trusted proxies, rate limits, body size, timeouts,
/// retries, CORS, security headers and the Idempotency-Key requirement.
/// </summary>
public static class EdgeExtensions
{
    public const string CorsPolicyName = "web";

    /// <summary>The read-your-writes token: sent by a client after a write, returned by the service (Wallet).</summary>
    public const string ReadAfterHeader = "X-Read-After";

    /// <summary>Response headers a browser script may read.</summary>
    private static readonly string[] ExposedHeaders =
    [
        "Location", "Retry-After", "Idempotency-Replayed", CorrelationIdMiddleware.HeaderName, "traceparent", ReadAfterHeader,
    ];

    public static WebApplicationBuilder AddEdge(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var configuration = builder.Configuration;

        // ---- Body size: Kestrel refuses a larger body; RequestSizeGuard answers 413 before forwarding one it can see.
        var limits = configuration.GetSection(RequestLimitsOptions.SectionName).Get<RequestLimitsOptions>() ?? new();
        builder.Services.Configure<RequestLimitsOptions>(configuration.GetSection(RequestLimitsOptions.SectionName));
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Limits.MaxRequestBodySize = limits.MaxRequestBodySize;
            kestrel.AddServerHeader = false;
        });

        // ---- Rate limits: flood guard, shared per-client buckets, concurrency, route tiers (RateLimiting/).
        builder.AddEdgeRateLimiting();

        // ---- Per-route timeouts, safe retries, the Idempotency-Key requirement, security headers.
        builder.AddGatewayTimeouts();
        builder.Services.Configure<RetryOptions>(configuration.GetSection(RetryOptions.SectionName));
        builder.Services.Configure<IdempotencyKeyOptions>(configuration.GetSection(IdempotencyKeyOptions.SectionName));
        builder.Services.Configure<SecurityHeadersOptions>(configuration.GetSection(SecurityHeadersOptions.SectionName));

        // ---- CORS for the web client (bearer tokens in a header: no credentials, no cookies).
        var cors = configuration.GetSection(GatewayCorsOptions.SectionName).Get<GatewayCorsOptions>() ?? new();
        builder.Services.AddCors(options => options.AddPolicy(CorsPolicyName, policy =>
        {
            policy.WithOrigins(cors.AllowedOrigins)
                .AllowAnyMethod()
                .WithHeaders("Authorization", "Content-Type", "Accept", "Idempotency-Key", "If-Match", ReadAfterHeader,
                    CorrelationIdMiddleware.HeaderName, "traceparent", "tracestate")
                .WithExposedHeaders(ExposedHeaders)
                .SetPreflightMaxAge(TimeSpan.FromMinutes(10));
        }));

        // ---- X-Forwarded-For/-Proto, believed only from trusted proxies (off by default).
        builder.Services.Configure<GatewayForwardedHeadersOptions>(configuration.GetSection(GatewayForwardedHeadersOptions.SectionName));
        builder.Services.AddSingleton<TrustedProxySet>();
        builder.Services.AddHostedService<TrustedProxyRefresher>();

        return builder;
    }

    /// <summary>Applies trusted forwarded headers when <c>ForwardedHeaders:Enabled</c>.</summary>
    public static WebApplication UseTrustedForwardedHeaders(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (app.Configuration.GetValue<bool>($"{GatewayForwardedHeadersOptions.SectionName}:Enabled"))
        {
            app.UseMiddleware<TrustedForwardedHeadersMiddleware>();
        }

        return app;
    }
}
