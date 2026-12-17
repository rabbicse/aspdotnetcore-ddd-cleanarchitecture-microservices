using System.Globalization;
using System.Net;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;

namespace Gateway.API.Edge;

/// <summary>The edge concerns in front of the proxy: rate limits, body size, CORS and forwarded headers.</summary>
public static class EdgeExtensions
{
    public const string CorsPolicyName = "web";

    /// <summary>Response headers a browser script may read.</summary>
    private static readonly string[] ExposedHeaders =
    [
        "Location", "Retry-After", "Idempotency-Replayed", CorrelationIdMiddleware.HeaderName, "traceparent",
    ];

    public static WebApplicationBuilder AddEdge(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var configuration = builder.Configuration;

        // ---- Body size: Kestrel refuses a larger body; RequestSizeGuard answers 413 before forwarding one it can see.
        var limits = configuration.GetSection(RequestLimitsOptions.SectionName).Get<RequestLimitsOptions>() ?? new();
        builder.Services.Configure<RequestLimitsOptions>(configuration.GetSection(RequestLimitsOptions.SectionName));
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Limits.MaxRequestBodySize = limits.MaxRequestBodySize);

        // ---- Rate limits: a token bucket per client.
        var rateLimiting = configuration.GetSection(RateLimitingOptions.SectionName).Get<RateLimitingOptions>() ?? new();
        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                !rateLimiting.Enabled || IsGatewayHealth(context.Request)
                    ? RateLimitPartition.GetNoLimiter("unlimited")
                    : RateLimitPartition.GetTokenBucketLimiter(ClientKey(context), _ => new TokenBucketRateLimiterOptions
                    {
                        TokenLimit = rateLimiting.TokenLimit,
                        TokensPerPeriod = rateLimiting.TokensPerPeriod,
                        ReplenishmentPeriod = rateLimiting.ReplenishmentPeriod,
                        QueueLimit = rateLimiting.QueueLimit,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        AutoReplenishment = true,
                    }));
            options.OnRejected = async (rejected, cancellationToken) =>
            {
                var context = rejected.HttpContext;
                if (rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.Response.Headers.RetryAfter =
                        Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                }

                await context.RequestServices.GetRequiredService<IProblemDetailsService>().TryWriteAsync(new ProblemDetailsContext
                {
                    HttpContext = context,
                    ProblemDetails =
                    {
                        Status = StatusCodes.Status429TooManyRequests,
                        Title = "Too many requests",
                        Detail = "The client's request rate limit was exceeded. Retry after the time in Retry-After.",
                    },
                }).ConfigureAwait(false);
            };
        });

        // ---- CORS for the web client (bearer tokens in a header: no credentials, no cookies).
        var cors = configuration.GetSection(GatewayCorsOptions.SectionName).Get<GatewayCorsOptions>() ?? new();
        builder.Services.AddCors(options => options.AddPolicy(CorsPolicyName, policy =>
        {
            policy.WithOrigins(cors.AllowedOrigins)
                .AllowAnyMethod()
                .WithHeaders("Authorization", "Content-Type", "Accept", "Idempotency-Key",
                    CorrelationIdMiddleware.HeaderName, "traceparent", "tracestate")
                .WithExposedHeaders(ExposedHeaders)
                .SetPreflightMaxAge(TimeSpan.FromMinutes(10));
        }));

        // ---- X-Forwarded-* from a trusted proxy in front of the gateway (off by default).
        var forwarded = configuration.GetSection(GatewayForwardedHeadersOptions.SectionName)
            .Get<GatewayForwardedHeadersOptions>() ?? new();
        builder.Services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            foreach (var proxy in forwarded.KnownProxies)
            {
                options.KnownProxies.Add(IPAddress.Parse(proxy));
            }

            foreach (var network in forwarded.KnownNetworks)
            {
                options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
            }
        });

        return builder;
    }

    /// <summary>
    /// The rate-limit partition: the verified token's <c>sub</c> when the gateway checks tokens, else the client
    /// address. An unverified token is never trusted for this (anyone could mint a new <c>sub</c> per request).
    /// </summary>
    public static string ClientKey(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.User.Identity?.IsAuthenticated == true && context.User.FindFirst("sub")?.Value is { Length: > 0 } sub)
        {
            return "sub:" + sub;
        }

        return "ip:" + (context.Connection.RemoteIpAddress?.ToString() ?? "unknown");
    }

    public static bool IsGatewayHealth(HttpRequest request) =>
        request.Path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase);

    /// <summary>Applies the forwarded headers when <c>ForwardedHeaders:Enabled</c>.</summary>
    public static WebApplication UseTrustedForwardedHeaders(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (app.Configuration.GetValue<bool>($"{GatewayForwardedHeadersOptions.SectionName}:Enabled"))
        {
            app.UseForwardedHeaders();
        }

        return app;
    }
}
