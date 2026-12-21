using Screening.API.Http;
using Screening.Application;
using Screening.Infrastructure;
using Screening.Infrastructure.Authentication;
using Screening.Infrastructure.Observability;
using Screening.Infrastructure.Persistence;
using Screening.Search.Elasticsearch.Infrastructure;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

// Screening.API: the HTTP composition root. The checks read and search API, the sanctions list's admin API, and the
// outbox relay.
// --migrate: apply the migrations and exit (compose's one-shot screening-migrate); the switch never reaches the host.
var migrateOnly = DatabaseMigrationExtensions.IsMigrateOnly(args, out var hostArgs);
var builder = WebApplication.CreateBuilder(hostArgs);

// ---- HTTP ------------------------------------------------------------------------------------
builder.Services.AddControllers();
builder.Services.AddProblemDetails(); // RFC 9457 for every error response
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddOpenApi();

// ---- Application and infrastructure ----------------------------------------------------------
builder.Services.AddApplications();
builder.Services.AddScreeningInfrastructureServices(builder.Configuration); // write store, outbox + relay to Kafka
builder.Services.AddScreeningSearch(builder.Configuration);                 // Elasticsearch: sanctions lookup, checks search
builder.Services.AddIdempotencyKeyCleanup(builder.Configuration);           // deletes expired Idempotency-Keys
builder.Services.AddScreenedNamePurge(builder.Configuration);              // erases screened names after 30 days

// ---- Authentication (Chabi bearer tokens; off in Testing) ------------------------------------
builder.AddAuth();

// ---- Observability (OpenTelemetry over OTLP; off in Testing) ----------------------------------
builder.AddObservability();

// ---- Health checks ---------------------------------------------------------------------------
// The database check ("db", tag "ready") is registered by the infrastructure.
builder.Services.AddHealthChecks();

var app = builder.Build();

// ---- Database migrations --------------------------------------------------------------------
// Compose applies them once, in screening-migrate (--migrate), before any replica starts, and turns MigrateOnStartup off;
// MigrateOnStartup stays for local runs with a single instance.
if (migrateOnly)
{
    await app.Services.MigrateScreeningDatabaseAsync().ConfigureAwait(false);
    return;
}

await app.Services.MigrateScreeningDatabaseIfEnabledAsync(app.Configuration).ConfigureAwait(false);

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
app.MapScreenings();
app.MapSanctions();

// Liveness: the process is up. Readiness: its dependencies answer.
// Both stay anonymous: probes carry no token.
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") })
    .AllowAnonymous();

await app.RunAsync().ConfigureAwait(false);

/// <summary>Exposed so <c>WebApplicationFactory&lt;Program&gt;</c> can host the API in tests.</summary>
public partial class Program;
