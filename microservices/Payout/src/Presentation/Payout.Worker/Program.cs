using Payout.Application;
using Payout.Infrastructure;
using Payout.Infrastructure.Observability;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

// Payout.Worker: the host of Payout's Kafka consumers. A skeleton: its handlers only log (TODO).
var builder = WebApplication.CreateBuilder(args);

// ---- Application and infrastructure ----------------------------------------------------------
builder.Services.AddApplications();
builder.Services.AddPayoutInfrastructureServices(builder.Configuration);

// ---- Consuming -------------------------------------------------------------------------------
// Inbox outermost (see KYC.Worker): payout.requests (wallet.payout-requested); retried, then dead-lettered to
// payout.dlq. Messaging:Consumer:Enabled=false in Testing.
builder.Services.AddPayoutConsumers(builder.Configuration);

// ---- Observability (OpenTelemetry over OTLP; off in Testing) ----------------------------------
builder.AddObservability();

// ---- Health checks ---------------------------------------------------------------------------
// The database check ("db", tag "ready") is registered by the infrastructure.
builder.Services.AddHealthChecks();

var app = builder.Build();

// Liveness: the process is up. Readiness: its dependencies answer. No other endpoints.
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });

await app.RunAsync().ConfigureAwait(false);

/// <summary>Exposed so <c>WebApplicationFactory&lt;Program&gt;</c> can host the worker in tests.</summary>
public partial class Program;
