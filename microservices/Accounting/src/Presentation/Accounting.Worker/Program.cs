using Accounting.Application;
using Accounting.Infrastructure;
using Accounting.Infrastructure.Observability;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

// Accounting.Worker: the host of Accounting's Kafka consumer. Each consumed event goes through its posting rule into
// the general ledger (balanced, append-only journal entries).
var builder = WebApplication.CreateBuilder(args);

// ---- Application and infrastructure ----------------------------------------------------------
builder.Services.AddApplications();
builder.Services.AddAccountingInfrastructureServices(builder.Configuration);

// ---- Consuming -------------------------------------------------------------------------------
// Inbox outermost (see KYC.Worker): wallet.events, screening.requests, payout.requests and payout.results (group
// "accounting"); retried, then dead-lettered to accounting.dlq. Messaging:Consumer:Enabled=false in Testing.
builder.Services.AddAccountingConsumers(builder.Configuration);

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
