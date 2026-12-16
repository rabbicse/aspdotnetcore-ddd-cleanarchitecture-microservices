using Wallet.Application;
using Wallet.Infrastructure;
using Wallet.Infrastructure.Observability;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

// Wallet.Worker: the host of Wallet's Kafka consumers. A skeleton: no consumers yet.
var builder = WebApplication.CreateBuilder(args);

// ---- Application and infrastructure ----------------------------------------------------------
builder.Services.AddApplications();
builder.Services.AddWalletInfrastructureServices(builder.Configuration);

// ---- Consuming -------------------------------------------------------------------------------
// TODO(messaging): once Mehedi.EventBus.Kafka 3.x is on nuget.org, register the consumers here, inbox outermost
//   (see KYC.Worker): kyc.customers (customer-verified), screening.results (transfer-*), payout.results (payout.*).

// ---- Observability (OpenTelemetry over OTLP; off in Testing) ----------------------------------
builder.AddObservability();

// ---- Health checks ---------------------------------------------------------------------------
// TODO: tag the database and broker checks "ready" once they exist.
builder.Services.AddHealthChecks();

var app = builder.Build();

// Liveness: the process is up. Readiness: its dependencies answer. No other endpoints.
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });

await app.RunAsync().ConfigureAwait(false);

/// <summary>Exposed so <c>WebApplicationFactory&lt;Program&gt;</c> can host the worker in tests.</summary>
public partial class Program;
