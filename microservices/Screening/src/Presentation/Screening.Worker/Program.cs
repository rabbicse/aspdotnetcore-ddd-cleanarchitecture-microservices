using Screening.Application;
using Screening.Infrastructure;
using Screening.Infrastructure.Observability;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

// Screening.Worker: the host of Screening's Kafka consumers (customer screening and transfer screening).
var builder = WebApplication.CreateBuilder(args);

// ---- Application and infrastructure ----------------------------------------------------------
builder.Services.AddApplications();
builder.Services.AddScreeningInfrastructureServices(builder.Configuration);

// ---- Consuming -------------------------------------------------------------------------------
// Inbox outermost (see KYC.Worker): kyc.customers (customer-created, customer-updated) and screening.requests;
// retried, then dead-lettered to screening.dlq. Messaging:Consumer:Enabled=false in Testing.
builder.Services.AddScreeningConsumers(builder.Configuration);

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
