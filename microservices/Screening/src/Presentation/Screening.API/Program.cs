using Screening.API.Http;
using Screening.Application;
using Screening.Infrastructure;
using Screening.Infrastructure.Observability;
using Screening.Infrastructure.Persistence;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

// Screening.API: the HTTP composition root. A skeleton: no business endpoints yet.
var builder = WebApplication.CreateBuilder(args);

// ---- HTTP ------------------------------------------------------------------------------------
builder.Services.AddControllers();
builder.Services.AddProblemDetails(); // RFC 9457 for every error response
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddOpenApi();

// ---- Application and infrastructure ----------------------------------------------------------
builder.Services.AddApplications();
builder.Services.AddScreeningInfrastructureServices(builder.Configuration); // write store, outbox + relay to Kafka

// ---- Observability (OpenTelemetry over OTLP; off in Testing) ----------------------------------
builder.AddObservability();

// ---- Health checks ---------------------------------------------------------------------------
// The database check ("db", tag "ready") is registered by the infrastructure.
builder.Services.AddHealthChecks();

var app = builder.Build();

// ---- Database migrations (opt-in: Database:MigrateOnStartup) ----------------------------------
await app.Services.MigrateScreeningDatabaseIfEnabledAsync(app.Configuration).ConfigureAwait(false);

// ---- Pipeline --------------------------------------------------------------------------------
app.UseExceptionHandler();
app.UseStatusCodePages(); // empty 4xx/5xx responses get a problem-details body

if (!app.Environment.IsProduction())
{
    // OpenAPI document at /openapi/v1.json
    app.MapOpenApi();
}

// TLS is terminated in front of the containers (the gateway, later), so there is no HTTPS redirection.

app.MapControllers();

// Liveness: the process is up. Readiness: its dependencies answer.
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });

await app.RunAsync().ConfigureAwait(false);

/// <summary>Exposed so <c>WebApplicationFactory&lt;Program&gt;</c> can host the API in tests.</summary>
public partial class Program;
