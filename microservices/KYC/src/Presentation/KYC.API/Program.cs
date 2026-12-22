using System.IO.Compression;
using KYC.API;
using KYC.API.Http;
using KYC.Analytics.ClickHouse.Infrastructure;
using KYC.Application;
using KYC.BackgroundJobs.Infrastructure;
using KYC.BackgroundJobs.Infrastructure.Persistence;
using KYC.Documents.S3.Infrastructure;
using KYC.EventDriven.Infrastructure;
using KYC.EventStore.EventStoreDB.Infrastructure;
using KYC.Hosting;
using KYC.Hosting.Health;
using KYC.Identity.Infrastructure;
using KYC.Observability.Infrastructure;
using KYC.Read.Mongo.Infrastructure;
using KYC.Search.Elasticsearch.Infrastructure;
using KYC.Write.Infrastructure;
using KYC.Write.Infrastructure.Persistence;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;

// --migrate: apply the migrations and exit (compose's one-shot kyc-migrate); the switch never reaches the host.
var migrateOnly = DatabaseMigrations.IsMigrateOnly(args, out var hostArgs);
var builder = WebApplication.CreateBuilder(hostArgs);

// The "Testing" environment is used by the in-process API tests; it has no databases (BackgroundJobs:Enabled=false).
var isTesting = builder.Environment.IsEnvironment("Testing");

// ---- HTTP ------------------------------------------------------------------------------------
builder.Services.Configure<GzipCompressionProviderOptions>(options => options.Level = CompressionLevel.Fastest);
builder.Services.AddResponseCompression(options => options.EnableForHttps = true);
builder.Services.AddControllers();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddOpenApi();

// ---- Application and infrastructure ----------------------------------------------------------
builder.Services.AddApplications();
// The customers are event sourced (ADR 0006): their streams in EventStoreDB are the source of truth. The publisher
// derives the integration events from the streams into the outbox; the relay sends them to Kafka. Projections run in
// KYC.Worker.
builder.Services.AddEventDrivenInfrastructureServices(builder.Configuration);
builder.Services.AddEventStoreInfrastructureServices(builder.Configuration);
builder.Services.AddWriteInfrastructureServices(builder.Configuration); // relational part; Database:Provider = Postgres | SqlServer
builder.Services.AddCustomerEventPublisher(builder.Configuration); // EventSourcing:Publisher:Enabled (off in Testing)
builder.Services.AddIdempotencyKeyCleanup(builder.Configuration); // deletes Idempotency-Key records after 24 h
builder.Services.AddReadInfrastructureServices(builder.Configuration);
builder.Services.AddCacheInfrastructureServices(builder.Configuration); // Cache:Provider = DistCache | Redis
builder.Services.AddSearchInfrastructureServices(builder.Configuration);
builder.Services.AddBackgroundJobsInfrastructureServices(builder.Configuration);
// Customer documents on S3 / MinIO (Documents:S3); off, with 503s from the document endpoints, when not configured.
builder.Services.AddDocumentStorageInfrastructureServices(builder.Configuration);

// ---- Observability (OpenTelemetry traces, metrics and logs over OTLP; off in Testing) ----------
builder.AddObservability();

// ---- Authentication (Chabi bearer tokens; off in Testing, Development and Docker) -------------
// Policies "kyc:read" and "kyc:review" require that permission; every other endpoint an authenticated caller.
builder.AddAuth();

builder.Services.AddAnalyticsInfrastructureServices(builder.Configuration);

// ---- Health checks ---------------------------------------------------------------------------
// /health/ready: the write database, the job store, and (shared with KYC.Worker) the event store, MongoDB, Kafka and
// the cache. Each check times out after ReadinessChecks.CheckTimeout.
builder.Services.AddHealthChecks()
    .AddDbContextCheck<ApplicationDbContext>("sql", tags: [ReadinessChecks.ReadyTag])
    .AddDbContextCheck<JobsDbContext>("jobs", tags: [ReadinessChecks.ReadyTag])
    .AddKycReadinessChecks(builder.Configuration);

var app = builder.Build();

// ---- Database migrations (write database, the provider's own migrations assembly, and the job store) ----------
// Compose applies them once, in kyc-migrate (--migrate), before any replica starts, and turns MigrateOnStartup off;
// MigrateOnStartup stays for local runs with a single instance (on in Development).
if (migrateOnly)
{
    await app.Services.MigrateKycDatabasesAsync();
    return;
}

if (app.Configuration.GetValue<bool>(DatabaseMigrations.MigrateOnStartupKey))
{
    await app.Services.MigrateKycDatabasesAsync();
}

// ---- Event store: the publisher's checkpoint, and the one-off import of the old customer tables (ADR 0006) ---------
// Before serving, so every event this version appends comes after the checkpoint.
if (!isTesting)
{
    await app.Services.InitializeCustomerEventStoreAsync();
}

// ---- Pipeline --------------------------------------------------------------------------------
app.UseExceptionHandler();
app.UseResponseCompression();

if (!app.Environment.IsProduction())
{
    // OpenAPI document at /openapi/v1.json
    app.MapOpenApi().AllowAnonymous();
}

// Containers and the test host terminate TLS elsewhere.
if (!app.Environment.IsEnvironment("Docker") && !isTesting)
{
    app.UseHttpsRedirection();
}

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

// Liveness: the process is up. Readiness: its dependencies answer. Both stay anonymous: probes carry no token.
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains(ReadinessChecks.ReadyTag) })
    .AllowAnonymous();

app.Run();

/// <summary>Exposed so <c>WebApplicationFactory&lt;Program&gt;</c> can host the API in tests.</summary>
public partial class Program;
