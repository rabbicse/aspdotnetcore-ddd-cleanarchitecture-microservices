using KYC.Analytics.ClickHouse.Infrastructure;
using KYC.Application;
using KYC.EventDriven.Infrastructure;
using KYC.Hosting;
using KYC.Observability.Infrastructure;
using KYC.Read.Mongo.Infrastructure;
using KYC.Search.Elasticsearch.Infrastructure;
using KYC.Worker;
using KYC.Write.Infrastructure.Persistence;
using Mehedi.EventBus.Kafka;
using Mehedi.EventBus.Outbox;

// KYC.Worker: the read side's event processor. It consumes kyc.customers, records each event in the inbox (same
// PostgreSQL / SQL Server database as the write model) and projects the customer's current state into the read stores.
var builder = Host.CreateApplicationBuilder(args);
var configuration = builder.Configuration;

// ---- Application and stores --------------------------------------------------------------------
builder.Services.AddApplications();
builder.Services.AddWriteInfrastructureServices(configuration); // snapshot reader and inbox table; Database:Provider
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
// transaction as the handler's database work. Failures are retried with backoff, then dead-lettered (kyc.customers.dlq).
builder.Services.AddEventDrivenInfrastructureServices(configuration)
    .AddInbox<ApplicationDbContext>()
    .AddCustomerProjections()
    .AddKafkaConsumer(consumer => ConsumerSettings.Apply(configuration, consumer));

builder.AddObservability();

var host = builder.Build();
host.Run();
