using Wallet.API.Http;
using Wallet.Application;
using Wallet.Infrastructure;
using Wallet.Infrastructure.Authentication;
using Wallet.Infrastructure.Observability;
using Wallet.Infrastructure.Persistence;
using Wallet.Infrastructure.Sharding.Resharding;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

// Wallet.API: the HTTP composition root. Wallets, top-ups, transfers and withdrawals (Controllers/), and the outbox
// relay that publishes Wallet's events to Kafka.
// --migrate: apply the migrations and exit (compose's one-shot wallet-migrate); the switch never reaches the host.
// --reshard <verb> ...: move virtual shards between physical shards and exit (compose's one-shot wallet-reshard, S3).
ReshardRequest? reshard;
string[] hostArgs;
try
{
    if (!ReshardCommandLine.TryParse(args, out reshard, out hostArgs))
    {
        reshard = null;
    }
}
catch (ArgumentException usage)
{
    Console.Error.WriteLine(usage.Message);
    Console.Error.WriteLine(ReshardCommandLine.Usage);
    return 2;
}

var migrateOnly = DatabaseMigrationExtensions.IsMigrateOnly(hostArgs, out hostArgs);
var builder = WebApplication.CreateBuilder(hostArgs);

// ---- HTTP ------------------------------------------------------------------------------------
builder.Services.AddControllers();
builder.Services.AddProblemDetails(); // RFC 9457 for every error response
builder.Services.AddExceptionHandler<ShardUnavailableExceptionHandler>(); // a shard down: 503 + Retry-After, not 500
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddOpenApi();

// ---- Application and infrastructure ----------------------------------------------------------
builder.Services.AddApplications();
builder.Services.AddWalletInfrastructureServices(builder.Configuration); // write store, outbox + relay to Kafka
builder.Services.AddIdempotencyKeyCleanup(builder.Configuration); // deletes expired Idempotency-Keys (off in Testing)

// ---- Authentication (Chabi bearer tokens; off in Testing) ------------------------------------
builder.AddAuth();

// ---- Observability (OpenTelemetry over OTLP; off in Testing) ----------------------------------
builder.AddObservability();

// ---- Health checks ---------------------------------------------------------------------------
// The database check ("db", tag "ready") is registered by the infrastructure.
builder.Services.AddHealthChecks();

var app = builder.Build();

// ---- Database migrations --------------------------------------------------------------------
// Compose applies them once, in wallet-migrate (--migrate), before any replica starts, and turns MigrateOnStartup off;
// MigrateOnStartup stays for local runs with a single instance.
if (migrateOnly)
{
    await app.Services.MigrateWalletDatabaseAsync().ConfigureAwait(false);
    return 0;
}

if (reshard is not null)
{
    return await app.Services.RunReshardAsync(reshard, Console.Out).ConfigureAwait(false);
}

await app.Services.MigrateWalletDatabaseIfEnabledAsync(app.Configuration).ConfigureAwait(false);

// The catalog's shard map before anything is served (S3): a replica started after a move must not route by the
// configured map. Wallet:Sharding:Catalog:Enabled=false keeps the configured one.
await app.Services.LoadShardMapAsync().ConfigureAwait(false);

// ---- Pipeline --------------------------------------------------------------------------------
app.UseExceptionHandler();
app.UseStatusCodePages(); // empty 4xx/5xx responses get a problem-details body

if (!app.Environment.IsProduction())
{
    // OpenAPI document at /openapi/v1.json
    app.MapOpenApi().AllowAnonymous();
}

// TLS is terminated in front of the containers (the gateway, later), so there is no HTTPS redirection.

app.UseAuthentication();
app.UseAuthorization();

// Read-your-writes: X-Read-After on every successful write; a GET that sends it back waits for the standby first.
app.UseReadAfterWrites();

app.MapControllers();
app.MapMe();

// Liveness: the process is up. Readiness: its dependencies answer.
// Both stay anonymous: probes carry no token.
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") })
    .AllowAnonymous();
app.MapShardHealth().AllowAnonymous(); // /health/shards: each shard up or down (503 while one is down; not readiness)

await app.RunAsync().ConfigureAwait(false);
return 0;

/// <summary>Exposed so <c>WebApplicationFactory&lt;Program&gt;</c> can host the API in tests.</summary>
public partial class Program;
