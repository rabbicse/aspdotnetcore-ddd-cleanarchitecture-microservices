using System.Diagnostics.Metrics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using Mehedi.Mediator;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Wallet.Application.Abstractions;
using Wallet.Application.Abstractions.ReadConsistency;
using Wallet.Application.UseCases.Wallets.Commands;
using Wallet.Infrastructure.Persistence;
using Wallet.Infrastructure.Persistence.Reads;

namespace Wallet.Infrastructure.IntegrationTests;

/// <summary>
/// <c>WAIT FOR LSN</c> on a lone PostgreSQL 19 primary: it is not in recovery, so a read after a write needs no wait,
/// and the statement takes no bind parameters (why the position is a validated literal).
/// </summary>
[Trait("Category", "Integration")]
public sealed class PrimaryReadConsistencyTests(PostgresFixture db) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task On_a_primary_the_wait_answers_not_in_recovery_and_the_read_sees_the_write()
    {
        var walletId = await db.OpenWalletAsync();
        await using var scope = db.CreateScope();
        var consistency = new PostgresReadConsistency(
            scope.ServiceProvider.GetRequiredService<WalletDbContext>(),
            new ReadReplica(db.ConnectionString),
            Options.Create(new ReadConsistencyOptions()),
            NullLogger<PostgresReadConsistency>.Instance);

        var position = await consistency.GetWritePositionAsync(CancellationToken.None);
        var outcome = await consistency.WaitForReplicaAsync(position!, CancellationToken.None);
        var wallet = await scope.ServiceProvider.GetRequiredService<IWalletReadStore>()
            .GetWalletAsync(walletId, CancellationToken.None);

        Assert.NotNull(position);
        Assert.Equal(ReplicaWaitOutcome.NotInRecovery, outcome);
        Assert.Equal(walletId, wallet?.Id);
        // The position is at or past everything committed before it was taken.
        Assert.True(await db.ScalarAsync<bool>(
            "SELECT pg_current_wal_insert_lsn() >= @p::pg_lsn", ("p", position!.Value)));
    }

    [Fact]
    public async Task Wait_takes_no_bind_parameters_so_the_position_is_a_literal()
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("WAIT FOR LSN $1 WITH (NO_THROW)", connection);
        command.Parameters.AddWithValue("0/1");

        var refused = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteScalarAsync());

        Assert.Equal(PostgresErrorCodes.SyntaxError, refused.SqlState);
    }
}

/// <summary>
/// Read-your-writes through Wallet.API on a primary and a standby that applies commits
/// <see cref="StandbyFixture.ApplyDelay"/> late: without <c>X-Read-After</c> a read right after a write is stale; with
/// it the read waits for the standby, or, when the standby is still behind after the timeout, reads the primary.
/// </summary>
[Trait("Category", "Integration")]
public sealed class StandbyReadConsistencyTests(StandbyFixture db) : IClassFixture<StandbyFixture>
{
    private const string Header = "X-Read-After";

    [Fact]
    public async Task A_read_with_the_writes_position_waits_for_the_standby_and_sees_the_write()
    {
        await using var api = new ApiFactory(db, waitTimeout: TimeSpan.FromSeconds(30));
        using var fallbacks = new FallbackCounter(api.Services);
        var walletId = await OpenWalletAsync(api);
        using var client = api.CreateClient();

        var (topUpId, position) = await TopUpAsync(client, walletId);
        using var stale = await GetTopUpAsync(client, topUpId, position: null);
        using var fresh = await GetTopUpAsync(client, topUpId, position);

        Assert.Equal(HttpStatusCode.NotFound, stale.StatusCode); // the standby has not applied it yet
        Assert.Equal(HttpStatusCode.OK, fresh.StatusCode);
        Assert.Equal("Pending", (await fresh.Content.ReadFromJsonAsync<TopUpBody>())!.Status);
        Assert.Equal(0, fallbacks.Count);
    }

    [Fact]
    public async Task A_standby_still_behind_after_the_timeout_hands_the_read_to_the_primary()
    {
        await using var api = new ApiFactory(db, waitTimeout: TimeSpan.FromMilliseconds(100));
        using var fallbacks = new FallbackCounter(api.Services);
        var walletId = await OpenWalletAsync(api);
        using var client = api.CreateClient();

        var (topUpId, position) = await TopUpAsync(client, walletId);
        using var answered = await GetTopUpAsync(client, topUpId, position);
        var onStandby = await StandbyFixture.ScalarAsync<long>(
            db.StandbyConnectionString, "SELECT count(*) FROM top_ups WHERE id = @id", ("id", topUpId));

        Assert.Equal(HttpStatusCode.OK, answered.StatusCode); // from the primary
        Assert.Equal("Pending", (await answered.Content.ReadFromJsonAsync<TopUpBody>())!.Status);
        Assert.Equal(0, onStandby); // the standby still lacks it: only the primary could have answered
        Assert.Equal(1, fallbacks.Count);
        Assert.Equal("timeout", fallbacks.LastReason);
    }

    [Fact]
    public async Task The_query_side_reads_the_standby_and_the_write_side_the_primary()
    {
        await using var api = new ApiFactory(db, waitTimeout: TimeSpan.FromSeconds(30));
        await using var scope = api.Services.CreateAsyncScope();

        var read = (WalletReadStore)scope.ServiceProvider.GetRequiredService<IWalletReadStore>();
        var inRecovery = await StandbyFixture.ScalarAsync<bool>(
            read.Context.Database.GetConnectionString()!, "SELECT pg_is_in_recovery()");
        var writeInRecovery = await StandbyFixture.ScalarAsync<bool>(
            scope.ServiceProvider.GetRequiredService<WalletDbContext>().Database.GetConnectionString()!,
            "SELECT pg_is_in_recovery()");

        Assert.True(inRecovery);
        Assert.False(writeInRecovery);
    }

    private static async Task<Guid> OpenWalletAsync(ApiFactory api)
    {
        await using var scope = api.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IMediator>()
            .Send(new OpenWalletCommand(Guid.NewGuid(), DateTime.UtcNow))).Value;
    }

    private static async Task<(Guid TopUpId, string Position)> TopUpAsync(HttpClient client, Guid walletId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"/api/wallets/{walletId}/top-ups", UriKind.Relative))
        {
            Content = JsonContent.Create(new { amount = 500 }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<AcceptedBody>();
        return (body!.TopUpId, Assert.Single(response.Headers.GetValues(Header)));
    }

    private static async Task<HttpResponseMessage> GetTopUpAsync(HttpClient client, Guid topUpId, string? position)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"/api/top-ups/{topUpId}", UriKind.Relative));
        if (position is not null)
        {
            request.Headers.Add(Header, position);
        }

        return await client.SendAsync(request);
    }

    private sealed record AcceptedBody(Guid TopUpId);

    private sealed record TopUpBody(Guid TopUpId, string Status);

    /// <summary>Wallet.API (Testing: no relay, no auth) on the primary, with the standby as its read connection.</summary>
    private sealed class ApiFactory(StandbyFixture db, TimeSpan waitTimeout) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            // UseSetting, not ConfigureAppConfiguration: Program reads the connection strings while it registers the
            // services, and only these settings (passed as arguments) are in place by then.
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:WalletConnection", db.PrimaryConnectionString);
            builder.UseSetting("ConnectionStrings:WalletReadConnection", db.StandbyConnectionString);
            builder.UseSetting("Wallet:ReadConsistency:WaitTimeout", waitTimeout.ToString("c", CultureInfo.InvariantCulture));
        }
    }

    /// <summary>Counts <c>wallet.read_consistency.fallbacks</c> of one host.</summary>
    private sealed class FallbackCounter : IDisposable
    {
        private readonly MeterListener _listener = new();
        private long _count;

        public FallbackCounter(IServiceProvider services)
        {
            var factory = services.GetRequiredService<IMeterFactory>();
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (ReferenceEquals(instrument.Meter.Scope, factory) && instrument.Name == ReadConsistencyMetrics.FallbacksName)
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
            {
                Interlocked.Add(ref _count, value);
                foreach (var tag in tags)
                {
                    if (tag.Key == "reason")
                    {
                        LastReason = tag.Value as string;
                    }
                }
            });
            _listener.Start();
        }

        public long Count => Interlocked.Read(ref _count);

        public string? LastReason { get; private set; }

        public void Dispose() => _listener.Dispose();
    }
}
