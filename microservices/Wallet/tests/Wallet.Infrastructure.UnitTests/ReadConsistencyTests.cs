using System.Diagnostics.Metrics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Wallet.Application.Abstractions;
using Wallet.Application.Abstractions.ReadConsistency;
using Wallet.Application.IntegrationEvents;
using Wallet.Infrastructure.Persistence;
using Wallet.Infrastructure.Persistence.Reads;

namespace Wallet.Infrastructure.UnitTests;

/// <summary>
/// Read-your-writes on a standby (docs/wallet/README.md, "Reads from the standby"): which connection a GET reads from
/// after <c>WAIT FOR LSN</c> answers, the statement itself, and the read-only context.
/// </summary>
public sealed class ReadConsistencyTests
{
    private static readonly ReadPosition Position = Parse("0/16B3748");

    // ---- routing: what the replica's answer means ---------------------------------------------------

    [Theory]
    [InlineData(ReplicaWaitOutcome.Reached)]
    [InlineData(ReplicaWaitOutcome.NotInRecovery)]
    public async Task A_replica_that_has_replayed_the_write_or_is_the_primary_serves_the_read(ReplicaWaitOutcome outcome)
    {
        using var harness = new RouterHarness(outcome);

        var source = await harness.Router.PrepareAsync(Position, CancellationToken.None);

        Assert.Equal(ReadSource.Replica, source);
        Assert.Equal(ReadSource.Replica, harness.Route.Source);
        Assert.Empty(harness.Fallbacks);
        await harness.Port.Received(1).WaitForReplicaAsync(Position, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(ReplicaWaitOutcome.TimedOut, "timeout")]
    [InlineData(ReplicaWaitOutcome.Failed, "error")]
    public async Task A_replica_still_behind_or_failing_sends_the_read_to_the_primary_and_counts_it(
        ReplicaWaitOutcome outcome, string reason)
    {
        using var harness = new RouterHarness(outcome);

        var source = await harness.Router.PrepareAsync(Position, CancellationToken.None);

        Assert.Equal(ReadSource.Primary, source);
        Assert.Equal(ReadSource.Primary, harness.Route.Source);
        var fallback = Assert.Single(harness.Fallbacks);
        Assert.Equal(1, fallback.Value);
        Assert.Equal(reason, fallback.Reason);
    }

    [Fact]
    public async Task A_request_without_a_position_reads_the_replica_and_never_waits()
    {
        using var harness = new RouterHarness(ReplicaWaitOutcome.TimedOut);

        Assert.Equal(ReadSource.Replica, harness.Route.Source);
        await harness.Port.DidNotReceiveWithAnyArgs().WaitForReplicaAsync(default!, default);
    }

    [Fact]
    public async Task A_cancelled_request_stops_waiting()
    {
        using var harness = new RouterHarness(ReplicaWaitOutcome.Reached);
        harness.Port.WaitForReplicaAsync(Position, Arg.Any<CancellationToken>())
            .ThrowsAsync(new OperationCanceledException());

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => harness.Router.PrepareAsync(Position, CancellationToken.None));
        Assert.Empty(harness.Fallbacks);
    }

    // ---- the statement: WAIT takes no bind parameters, so the literal comes from a validated position ----

    [Fact]
    public void The_wait_statement_puts_the_validated_position_and_the_timeout_in_literals()
    {
        Assert.Equal(
            "WAIT FOR LSN '0/16B3748' WITH (MODE 'standby_replay', TIMEOUT '2000ms', NO_THROW)",
            PostgresReadConsistency.WaitStatement(Position, TimeSpan.FromSeconds(2)));
    }

    [Theory]
    [InlineData(0.2, "1ms")] // never 0, which would wait forever
    [InlineData(1.0, "1ms")]
    [InlineData(1.5, "2ms")]
    [InlineData(250.0, "250ms")]
    public void The_timeout_is_whole_milliseconds_rounded_up(double milliseconds, string literal)
    {
        var statement = PostgresReadConsistency.WaitStatement(Position, TimeSpan.FromMilliseconds(milliseconds));

        Assert.Contains($"TIMEOUT '{literal}'", statement, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("0/1' WITH (TIMEOUT '0'); --")]
    [InlineData("0/1'; DROP TABLE wallets; --")]
    public void Nothing_but_a_log_sequence_number_reaches_the_statement(string hostile)
    {
        // The only way to a statement is a ReadPosition, and a ReadPosition is hex/hex (ReadPositionTests).
        Assert.False(ReadPosition.TryParse(hostile, out _));
    }

    [Fact]
    public void The_wait_timeout_must_be_positive_and_below_the_servers_limit()
    {
        Assert.Throws<OptionsValidationException>(() => BuildWithTimeout("00:00:00"));
        Assert.Throws<OptionsValidationException>(() => BuildWithTimeout("30.00:00:00"));
        Assert.Equal(TimeSpan.FromSeconds(2), BuildWithTimeout(null));
        Assert.Equal(TimeSpan.FromMilliseconds(300), BuildWithTimeout("00:00:00.300"));
    }

    // ---- the read side on SQLite (the test provider): no positions, read-only context ------------------

    [Fact]
    public async Task Without_postgres_there_is_no_write_position_and_nothing_to_wait_for()
    {
        await using var store = new TestWriteStore(new WalletIntegrationEventMapper());
        await using var scope = store.CreateScope();
        var consistency = new PostgresReadConsistency(
            scope.ServiceProvider.GetRequiredService<WalletDbContext>(),
            new ReadReplica(null),
            Options.Create(new ReadConsistencyOptions()),
            NullLogger<PostgresReadConsistency>.Instance);

        Assert.Null(await consistency.GetWritePositionAsync(CancellationToken.None));
        Assert.Equal(ReplicaWaitOutcome.NotInRecovery,
            await consistency.WaitForReplicaAsync(Position, CancellationToken.None));
    }

    [Fact]
    public async Task The_read_context_tracks_nothing_and_cannot_save()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<WalletDbContext>().UseSqlite(connection).AsReadOnly().Options;
        await using var context = new WalletDbContext(options);
        await context.Database.EnsureCreatedAsync();
        context.Add(Domain.Wallets.WalletAccount.Open(Guid.NewGuid(), Guid.NewGuid(), TimeProvider.System, null, DateTime.UtcNow));

        Assert.Equal(QueryTrackingBehavior.NoTracking, context.ChangeTracker.QueryTrackingBehavior);
        Assert.Throws<InvalidOperationException>(() => context.SaveChanges());
        await Assert.ThrowsAsync<InvalidOperationException>(() => context.SaveChangesAsync());
        Assert.Equal(0, await context.Set<Domain.Wallets.WalletAccount>().CountAsync());
    }

    [Fact]
    public async Task Without_a_read_connection_the_read_store_reads_the_write_database()
    {
        await using var store = new TestWriteStore(new WalletIntegrationEventMapper());
        var walletId = Guid.NewGuid();
        await using (var write = store.CreateScope())
        {
            var customerId = Guid.NewGuid();
            write.ServiceProvider.GetRequiredService<Domain.Customers.IVerifiedCustomerRepository>()
                .Add(Domain.Customers.VerifiedCustomer.Record(customerId, DateTime.UtcNow, "owner-1"));
            write.ServiceProvider.GetRequiredService<Domain.Wallets.IWalletRepository>().Add(
                Domain.Wallets.WalletAccount.Open(walletId, customerId, TimeProvider.System, "owner-1", DateTime.UtcNow));
            await write.ServiceProvider.GetRequiredService<Mehedi.Core.SharedKernel.IUnitOfWork>().SaveChangesAsync();
        }

        await using var read = store.CreateScope();
        var reads = read.ServiceProvider.GetRequiredService<IWalletReadStore>();
        var wallet = await reads.GetWalletAsync(walletId, CancellationToken.None);

        Assert.Equal(walletId, wallet?.Id);
        Assert.Empty(read.ServiceProvider.GetRequiredService<WalletDbContext>().ChangeTracker.Entries());
    }

    [Fact]
    public void With_a_read_connection_reads_use_it_until_a_request_falls_back_to_the_primary()
    {
        var services = new ServiceCollection().AddLogging();
        var configuration = Configuration(new Dictionary<string, string?>
        {
            ["ConnectionStrings:WalletReadConnection"] = "Host=standby;Database=wallet",
        });
        services.AddWalletInfrastructureServices(configuration);
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        using (var scope = provider.CreateScope())
        {
            var replica = scope.ServiceProvider.GetRequiredKeyedService<WalletDbContext>(ReadOnlyWalletContext.ServiceKey);
            Assert.Equal("Host=standby;Database=wallet", replica.Database.GetConnectionString());
            Assert.Equal(QueryTrackingBehavior.NoTracking, replica.ChangeTracker.QueryTrackingBehavior);
            Assert.NotSame(replica, scope.ServiceProvider.GetRequiredService<WalletDbContext>());
            Assert.Same(replica, ((WalletReadStore)scope.ServiceProvider.GetRequiredService<IWalletReadStore>()).Context);
        }

        using (var scope = provider.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ReadRoute>().ReadFromPrimary();
            Assert.Same(
                scope.ServiceProvider.GetRequiredService<WalletDbContext>(),
                ((WalletReadStore)scope.ServiceProvider.GetRequiredService<IWalletReadStore>()).Context);
        }

        Assert.True(provider.GetRequiredService<ReadReplica>().IsConfigured);
    }

    [Fact]
    public void Without_a_read_connection_there_is_no_replica()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddWalletInfrastructureServices(Configuration([]));
        using var provider = services.BuildServiceProvider();

        Assert.False(provider.GetRequiredService<ReadReplica>().IsConfigured);
        Assert.Null(provider.GetKeyedService<WalletDbContext>(ReadOnlyWalletContext.ServiceKey));
    }

    // ---- helpers ----------------------------------------------------------------------------------------

    private static ReadPosition Parse(string text) =>
        ReadPosition.TryParse(text, out var position) ? position : throw new ArgumentException(text);

    private static IConfiguration Configuration(Dictionary<string, string?> values)
    {
        values.TryAdd("ConnectionStrings:WalletConnection", "Host=primary;Database=wallet");
        values.TryAdd("ConnectionStrings:Kafka", "localhost:1");
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    private static TimeSpan BuildWithTimeout(string? timeout)
    {
        var values = new Dictionary<string, string?>();
        if (timeout is not null)
        {
            values["Wallet:ReadConsistency:WaitTimeout"] = timeout;
        }

        var services = new ServiceCollection().AddLogging();
        services.AddWalletInfrastructureServices(Configuration(values));
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IOptions<ReadConsistencyOptions>>().Value.WaitTimeout;
    }

    /// <summary>The router on a fake port, with the fallback counter observed.</summary>
    private sealed class RouterHarness : IDisposable
    {
        private readonly ServiceProvider _metrics;
        private readonly MeterListener _listener = new();

        public RouterHarness(ReplicaWaitOutcome outcome)
        {
            Port.WaitForReplicaAsync(Arg.Any<ReadPosition>(), Arg.Any<CancellationToken>()).Returns(outcome);
            _metrics = new ServiceCollection().AddMetrics().BuildServiceProvider();
            var factory = _metrics.GetRequiredService<IMeterFactory>();
            var metrics = new ReadConsistencyMetrics(factory);
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (ReferenceEquals(instrument.Meter.Scope, factory)
                    && instrument.Name == ReadConsistencyMetrics.FallbacksName)
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
            {
                string? reason = null;
                foreach (var tag in tags)
                {
                    if (tag.Key == "reason")
                    {
                        reason = tag.Value as string;
                    }
                }

                Fallbacks.Add((value, reason));
            });
            _listener.Start();
            Router = new ReadAfterWriteRouter(Port, Route, metrics, NullLogger<ReadAfterWriteRouter>.Instance);
        }

        public IReadConsistency Port { get; } = Substitute.For<IReadConsistency>();

        public ReadRoute Route { get; } = new();

        public ReadAfterWriteRouter Router { get; }

        public List<(long Value, string? Reason)> Fallbacks { get; } = [];

        public void Dispose()
        {
            _listener.Dispose();
            _metrics.Dispose();
        }
    }
}
