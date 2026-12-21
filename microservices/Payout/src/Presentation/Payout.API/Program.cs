using Payout.API.Http;
using Payout.Application;
using Payout.Infrastructure;
using Payout.Infrastructure.Authentication;
using Payout.Infrastructure.Observability;
using Payout.Infrastructure.Persistence;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

// Payout.API: the HTTP composition root. Read-only payouts (GET /api/payouts/*); it also runs the outbox relay.
// --migrate: apply the migrations and exit (compose's one-shot payout-migrate); the switch never reaches the host.
var migrateOnly = DatabaseMigrationExtensions.IsMigrateOnly(args, out var hostArgs);
var builder = WebApplication.CreateBuilder(hostArgs);

// ---- HTTP ------------------------------------------------------------------------------------
builder.Services.AddControllers();
builder.Services.AddProblemDetails(); // RFC 9457 for every error response
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddOpenApi();

// ---- Application and infrastructure ----------------------------------------------------------
builder.Services.AddApplications();
builder.Services.AddPayoutInfrastructureServices(builder.Configuration); // write store, outbox + relay to Kafka

// ---- Authentication (Chabi bearer tokens; off in Testing) ------------------------------------
builder.AddAuth();

// ---- Observability (OpenTelemetry over OTLP; off in Testing) ----------------------------------
builder.AddObservability();

// ---- Health checks ---------------------------------------------------------------------------
// The database check ("db", tag "ready") is registered by the infrastructure.
builder.Services.AddHealthChecks();

var app = builder.Build();

// ---- Database migrations --------------------------------------------------------------------
// Compose applies them once, in payout-migrate (--migrate), before any replica starts, and turns MigrateOnStartup off;
// MigrateOnStartup stays for local runs with a single instance.
if (migrateOnly)
{
    await app.Services.MigratePayoutDatabaseAsync().ConfigureAwait(false);
    return;
}

await app.Services.MigratePayoutDatabaseIfEnabledAsync(app.Configuration).ConfigureAwait(false);

// ---- Pipeline --------------------------------------------------------------------------------
app.UseExceptionHandler();
app.UseStatusCodePages(); // empty 4xx/5xx responses get a problem-details body

if (!app.Environment.IsProduction())
{
    // OpenAPI document at /openapi/v1.json
    app.MapOpenApi().AllowAnonymous();
}

// TLS is terminated in front of the containers (the gateway, later), so there is no HTTPS redirection.

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapMe();

// Liveness: the process is up. Readiness: its dependencies answer.
// Both stay anonymous: probes carry no token.
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") })
    .AllowAnonymous();

await app.RunAsync().ConfigureAwait(false);

/// <summary>Exposed so <c>WebApplicationFactory&lt;Program&gt;</c> can host the API in tests.</summary>
public partial class Program;
