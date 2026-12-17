using Payout.Application;
using Payout.Infrastructure;
using Payout.Infrastructure.Observability;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

// Payout.Worker: the host of Payout's Kafka consumer (records payout requests) and of the durable payout processor
// (calls the fake bank, retries with backoff, reports the outcome through the outbox).
var builder = WebApplication.CreateBuilder(args);

// ---- Application and infrastructure ----------------------------------------------------------
builder.Services.AddApplications();
builder.Services.AddPayoutInfrastructureServices(builder.Configuration);

// ---- Consuming -------------------------------------------------------------------------------
// Inbox outermost (see KYC.Worker): payout.requests (wallet.payout-requested); retried, then dead-lettered to
// payout.dlq. Messaging:Consumer:Enabled=false in Testing.
builder.Services.AddPayoutConsumers(builder.Configuration);

// ---- Paying out ------------------------------------------------------------------------------
// Claims due payouts (FOR UPDATE SKIP LOCKED, leases), calls the fake bank, retries transient failures with backoff.
// Payout:Processor:Enabled=false in Testing.
builder.Services.AddPayoutProcessor(builder.Configuration);

// ---- Stuck-payout metrics ----------------------------------------------------------------------
// Counts the pending payouts every Payout:Monitoring:Interval; payout.pending.stuck.count drives the PayoutsStuckPending
// alert (devops/observability/alerts). Payout:Monitoring:Enabled=false in Testing.
builder.Services.AddPayoutMonitoring(builder.Configuration);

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
