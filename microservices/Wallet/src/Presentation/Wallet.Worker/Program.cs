using Wallet.Application;
using Wallet.Infrastructure;
using Wallet.Infrastructure.Observability;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

// Wallet.Worker: the host of Wallet's Kafka consumers: opens, suspends, reactivates and closes wallets (kyc.customers:
// customer-verified, -updated, -rejected, -deleted), credits top-ups (partners.card-charge-results) and drives the
// transfer and withdrawal sagas (screening.results, payout.results); it also times out transfers Screening never
// answers, asks again for top-up charges the card gateway never answered, and counts stuck top-ups and withdrawals.
// Its outbox rows are published by Wallet.API's relay.
var builder = WebApplication.CreateBuilder(args);

// ---- Application and infrastructure ----------------------------------------------------------
builder.Services.AddApplications();
builder.Services.AddWalletInfrastructureServices(builder.Configuration);

// ---- Consuming -------------------------------------------------------------------------------
// Inbox outermost (see KYC.Worker): kyc.customers (customer-verified/-updated/-rejected/-deleted), screening.results (transfer-*),
// payout.results (payout.*), partners.card-charge-results (partners.card-charge-*); retried, then dead-lettered to
// wallet.dlq. Messaging:Consumer:Enabled=false in Testing.
builder.Services.AddWalletConsumers(builder.Configuration);

// ---- Sagas -----------------------------------------------------------------------------------
// Transfer timeout sweep (Sagas:TransferTimeout), top-up re-ask sweep (Sagas:TopUpResendAfter) and the stuck top-up /
// withdrawal gauges (Sagas:Monitoring); all off in Testing.
builder.Services.AddWalletSagaSupervision(builder.Configuration);

// ---- Observability (OpenTelemetry over OTLP; off in Testing) ----------------------------------
builder.AddObservability();

// ---- Health checks ---------------------------------------------------------------------------
// The database check ("db", tag "ready") is registered by the infrastructure.
builder.Services.AddHealthChecks();

var app = builder.Build();

// The catalog's shard map before anything is consumed (S3): a replica started after a move must not route by the
// configured map.
await app.Services.LoadShardMapAsync().ConfigureAwait(false);

// Liveness: the process is up. Readiness: its dependencies answer. No other endpoints.
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });
app.MapShardHealth(); // /health/shards: each shard up or down (not readiness)

await app.RunAsync().ConfigureAwait(false);

/// <summary>Exposed so <c>WebApplicationFactory&lt;Program&gt;</c> can host the worker in tests.</summary>
public partial class Program;
