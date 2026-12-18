using KYC.Analytics.ClickHouse.Infrastructure;
using KYC.Application;
using KYC.EventDriven.Infrastructure;
using KYC.EventStore.EventStoreDB.Infrastructure;
using KYC.Hosting;
using KYC.Hosting.Health;
using KYC.Observability.Infrastructure;
using KYC.Read.Mongo.Infrastructure;
using KYC.Search.Elasticsearch.Infrastructure;
using KYC.Worker;
using KYC.Write.Infrastructure;
using KYC.Write.Infrastructure.Persistence;
using Mehedi.EventBus.Outbox;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

// KYC.Worker: the event processor. It consumes kyc.customers and projects the customer's current state into the read
// stores, and consumes Screening's results (screening.results) and verifies or rejects the customer. Both record each
// event in the inbox (same PostgreSQL / SQL Server database as the write model).
// A web host rather than a bare generic host only so it can answer /health/live and /health/ready (as Wallet.Worker
// and the other workers do); it maps no other endpoints.
var builder = WebApplication.CreateBuilder(args);
var configuration = builder.Configuration;

// ---- Application and stores --------------------------------------------------------------------
builder.Services.AddApplications();
// The customers live in their EventStoreDB streams (ADR 0006): loaded for screening results and for the projections.
builder.Services.AddEventStoreInfrastructureServices(configuration);
builder.Services.AddWriteInfrastructureServices(configuration); // repository, snapshot reader, inbox table; Database:Provider
builder.Services.AddReadInfrastructureServices(configuration);  // MongoDB read model
builder.Services.AddCacheInfrastructureServices(configuration); // invalidated after each projection

// Search is optional here: without ConnectionStrings:Elasticsearch the index is simply not maintained, instead of
// every message failing and ending in the dead-letter topic.
if (!string.IsNullOrWhiteSpace(configuration.GetConnectionString(KYC.Search.Elasticsearch.Infrastructure.DependencyInjection.ConnectionStringName)))
{
    builder.Services.AddSearchInfrastructureServices(configuration);
}

builder.Services.AddAnalyticsFeedServices(configuration); // only when Analytics:Enabled

// ---- Consuming ---------------------------------------------------------------------------------
// The inbox is the outermost filter: a redelivered event is skipped, and a handled one is marked in the same
// transaction as the handler's database work. Failures are retried with backoff, then dead-lettered
// (kyc.customers.dlq for the projections, kyc.dlq for screening results).
builder.Services.AddEventDrivenInfrastructureServices(configuration)
    .AddInbox<ApplicationDbContext>()
    .AddKycConsumers(configuration); // kyc-projections on kyc.customers, kyc-screening on screening.results

builder.AddObservability();
// Counts the Pending customers in the read model every Monitoring:PendingCustomers:Interval; the stuck count drives the
// CustomersStuckPending alert (devops/observability/alerts/kyc.rules.yml). Off in Testing.
builder.Services.AddPendingCustomerMonitor(configuration);

// ---- Health checks -----------------------------------------------------------------------------
// /health/ready: the write database (inbox), the event store, MongoDB, Kafka and the cache; each check times out
// after ReadinessChecks.CheckTimeout. /health/live runs none (the container probe).
builder.Services.AddHealthChecks()
    .AddDbContextCheck<ApplicationDbContext>("sql", tags: [ReadinessChecks.ReadyTag])
    .AddKycReadinessChecks(configuration);

var app = builder.Build();

// The publisher's checkpoint must exist before this process appends (screening decisions); idempotent (ADR 0006).
await app.Services.InitializeCustomerEventStoreAsync();

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains(ReadinessChecks.ReadyTag) });

await app.RunAsync();
