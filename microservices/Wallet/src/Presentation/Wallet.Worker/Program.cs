using Wallet.Application;
using Wallet.Infrastructure;
using Wallet.Infrastructure.Observability;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

// Wallet.Worker: the host of Wallet's Kafka consumers: opens wallets (kyc.customer-verified.v1) and drives the transfer
// and withdrawal sagas (screening.results, payout.results). Its outbox rows are published by Wallet.API's relay.
var builder = WebApplication.CreateBuilder(args);

// ---- Application and infrastructure ----------------------------------------------------------
builder.Services.AddApplications();
builder.Services.AddWalletInfrastructureServices(builder.Configuration);

// ---- Consuming -------------------------------------------------------------------------------
// Inbox outermost (see KYC.Worker): kyc.customers (customer-verified), screening.results (transfer-*),
// payout.results (payout.*); retried, then dead-lettered to wallet.dlq. Messaging:Consumer:Enabled=false in Testing.
builder.Services.AddWalletConsumers(builder.Configuration);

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
