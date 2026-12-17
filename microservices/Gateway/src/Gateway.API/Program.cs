using System.Text.Json;
using Gateway.API.Authentication;
using Gateway.API.Edge;
using Gateway.API.Health;
using Gateway.API.Observability;
using Gateway.API.Proxy;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;

// Gateway.API: the single public entry point. A YARP reverse proxy whose routes and clusters come from configuration
// (section ReverseProxy): /kyc, /wallet, /screening, /payout, /analytics, /accounting and /realtime (WebSockets), each
// prefix stripped before the request reaches the service. See README.md.
var builder = WebApplication.CreateBuilder(args);

// ---- HTTP ------------------------------------------------------------------------------------
builder.Services.AddProblemDetails(); // RFC 9457 bodies for the gateway's own errors (413, 429, 502, 503, 504)

// ---- Reverse proxy ---------------------------------------------------------------------------
builder.Services.AddReverseProxy()
    .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"))
    .AddTransforms<LocationRewriteTransformProvider>();

// ---- Edge concerns: rate limits, body size, CORS, forwarded headers -------------------------
builder.AddEdge();

// ---- Authentication at the edge (optional; the services verify tokens in any case) -----------
builder.AddEdgeAuthentication();

// ---- Observability (OpenTelemetry over OTLP; off in Testing) ----------------------------------
builder.AddObservability();

// ---- Health checks ---------------------------------------------------------------------------
builder.Services.Configure<GatewayHealthOptions>(builder.Configuration.GetSection(GatewayHealthOptions.SectionName));
builder.Services.AddHealthChecks().AddCheck<UpstreamHealthCheck>("upstreams", tags: ["ready"]);

var app = builder.Build();

// ---- Pipeline --------------------------------------------------------------------------------
// TLS is terminated in front of the gateway (or not at all on the local stack), so there is no HTTPS redirection.
app.UseTrustedForwardedHeaders();
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseExceptionHandler();
app.UseStatusCodePages(); // empty 4xx/5xx answers of the gateway itself (401, 404) get a problem body

app.UseRouting();
app.UseCors(EdgeExtensions.CorsPolicyName); // before authentication: a preflight carries no token
app.UseAuthentication();
app.UseRateLimiter(); // after authentication (partition by verified sub), before authorization (401 floods count too)
app.UseAuthorization();
app.UseWebSockets();

// Liveness: the process is up. Readiness: YARP's active health checks (see UpstreamHealthCheck). Never rate limited.
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready"),
    ResultStatusCodes =
    {
        [HealthStatus.Healthy] = StatusCodes.Status200OK,
        [HealthStatus.Degraded] = StatusCodes.Status200OK,
        [HealthStatus.Unhealthy] = StatusCodes.Status503ServiceUnavailable,
    },
    ResponseWriter = WriteHealthAsync,
}).AllowAnonymous();

app.MapReverseProxy(proxy =>
{
    proxy.UseMiddleware<RequestSizeGuardMiddleware>();
    proxy.UseMiddleware<ProxyErrorMiddleware>();
    // YARP's default pipeline (what MapReverseProxy() without arguments adds).
    proxy.UseSessionAffinity();
    proxy.UseLoadBalancing();
    proxy.UsePassiveHealthChecks();
});

await app.RunAsync().ConfigureAwait(false);

// {"status":"Degraded","services":{"kyc":"healthy","accounting":"unhealthy",...}}
static Task WriteHealthAsync(HttpContext context, HealthReport report)
{
    context.Response.ContentType = "application/json";
    var services = report.Entries.TryGetValue("upstreams", out var upstreams) ? upstreams.Data : null;
    return context.Response.WriteAsync(JsonSerializer.Serialize(new { status = report.Status.ToString(), services }));
}

/// <summary>Exposed so <c>WebApplicationFactory&lt;Program&gt;</c> can host the gateway in tests.</summary>
public partial class Program;
