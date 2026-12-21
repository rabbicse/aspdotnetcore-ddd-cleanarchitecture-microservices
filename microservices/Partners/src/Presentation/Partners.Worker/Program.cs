using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Partners.Application;
using Partners.Infrastructure;
using Partners.Infrastructure.Observability;
using Partners.Infrastructure.Persistence;

// Partners.Worker: the fake card gateway and the fake bank, reachable only through Kafka. It consumes the requests
// (partners.card-charge-requests, partners.bank-payment-requests), keeps each fake's memory in PostgreSQL and publishes
// the answers (partners.card-charge-results, partners.bank-payment-results) through the outbox relay it hosts itself.
// --migrate: apply the migrations and exit (compose's one-shot partners-migrate); the switch never reaches the host.
var migrateOnly = DatabaseMigrationExtensions.IsMigrateOnly(args, out var hostArgs);
var builder = WebApplication.CreateBuilder(hostArgs);

// ---- Application and infrastructure ----------------------------------------------------------
builder.Services.AddApplications();
builder.Services.AddPartnersInfrastructureServices(builder.Configuration); // write store, outbox + relay to Kafka

// ---- Consuming -------------------------------------------------------------------------------
// Inbox outermost (see KYC.Worker): retried, then dead-lettered to partners.dlq. Messaging:Consumer:Enabled=false in Testing.
builder.Services.AddPartnersConsumers(builder.Configuration);

// ---- Observability (OpenTelemetry over OTLP; off in Testing) ----------------------------------
builder.AddObservability();

// ---- Health checks ---------------------------------------------------------------------------
// The database check ("db", tag "ready") is registered by the infrastructure.
builder.Services.AddHealthChecks();

var app = builder.Build();

// ---- Database migrations --------------------------------------------------------------------
// Compose applies them once, in partners-migrate (--migrate), before any replica starts, and turns MigrateOnStartup off;
// MigrateOnStartup stays for local runs with a single instance.
if (migrateOnly)
{
    await app.Services.MigratePartnersDatabaseAsync().ConfigureAwait(false);
    return;
}

await app.Services.MigratePartnersDatabaseIfEnabledAsync(app.Configuration).ConfigureAwait(false);

// Liveness: the process is up. Readiness: its dependencies answer. No other endpoints.
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });

await app.RunAsync().ConfigureAwait(false);

/// <summary>Exposed so <c>WebApplicationFactory&lt;Program&gt;</c> can host the worker in tests.</summary>
public partial class Program;
