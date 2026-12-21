using Notification.Application;
using Notification.Infrastructure;
using Notification.Infrastructure.Observability;
using Notification.Infrastructure.Persistence;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

// Notification.Worker: the host of Notification's Kafka consumers. Each consumed event becomes one or two emails,
// sent over SMTP (the message sandbox in compose) and recorded in the notifications log.
// --migrate: apply the migrations and exit (compose's one-shot notification-migrate); the switch never reaches the host.
var migrateOnly = DatabaseMigrationExtensions.IsMigrateOnly(args, out var hostArgs);
var builder = WebApplication.CreateBuilder(hostArgs);

// ---- Application and infrastructure ----------------------------------------------------------
builder.Services.AddApplications();
builder.Services.AddNotificationInfrastructureServices(builder.Configuration);

// ---- Consuming -------------------------------------------------------------------------------
// Inbox outermost (see KYC.Worker): wallet.events (all) and kyc.customers (customer-rejected); retried, then
// dead-lettered to notification.dlq. Messaging:Consumer:Enabled=false in Testing.
builder.Services.AddNotificationConsumers(builder.Configuration);

// ---- Observability (OpenTelemetry over OTLP; off in Testing) ----------------------------------
builder.AddObservability();

// ---- Health checks ---------------------------------------------------------------------------
// The database check ("db", tag "ready") is registered by the infrastructure.
builder.Services.AddHealthChecks();

var app = builder.Build();

// ---- Database migrations --------------------------------------------------------------------
// Compose applies them once, in notification-migrate (--migrate), before any replica starts, and turns MigrateOnStartup off;
// MigrateOnStartup stays for local runs with a single instance.
if (migrateOnly)
{
    await app.Services.MigrateNotificationDatabaseAsync().ConfigureAwait(false);
    return;
}

await app.Services.MigrateNotificationDatabaseIfEnabledAsync(app.Configuration).ConfigureAwait(false);

// Liveness: the process is up. Readiness: its dependencies answer. No other endpoints.
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });

await app.RunAsync().ConfigureAwait(false);

/// <summary>Exposed so <c>WebApplicationFactory&lt;Program&gt;</c> can host the worker in tests.</summary>
public partial class Program;
