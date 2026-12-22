using System.Text.RegularExpressions;
using Cassandra;
using Mehedi.EventBus;
using Mehedi.EventBus.Kafka;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Wallet.Application;
using Wallet.Application.Abstractions.Activity;
using Wallet.Application.IntegrationEvents;
using Wallet.Application.UseCases.Activity;
using Wallet.Infrastructure.Activity;

namespace Wallet.Infrastructure.UnitTests;

/// <summary>
/// The activity feed's wiring: the projection consumer (its own dispatcher: no inbox, waits while the store is down,
/// dead-letters only real failures), the registration by <c>WalletActivity:Enabled</c>, and the schema kept equal to
/// devops/scylla/wallet-activity.cql. ScyllaDB itself is in the integration tests.
/// </summary>
public partial class ActivityTests
{
    // ---- the consumer ----------------------------------------------------------------------------

    [Fact]
    public async Task A_wallet_event_is_projected_without_the_inbox()
    {
        var store = Store();
        await using var provider = Services(store);
        var @event = new WalletToppedUpIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 500, "BDT", 500);

        var outcome = await Consumer(provider).DispatchAsync(Message(provider, "wallet.topped-up.v1", @event), "wallet-activity", CancellationToken.None);

        Assert.Equal(DispatchOutcome.Handled, outcome);
        await store.Received(1).AppendAsync(
            Arg.Is<IReadOnlyList<WalletActivityEntry>>(rows => rows.Single().EventId == @event.EventId), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Events_that_are_not_activity_are_skipped()
    {
        var store = Store();
        await using var provider = Services(store);
        var request = new CardChargeRequestedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), 100, "BDT");

        var known = await Consumer(provider).DispatchAsync(Message(provider, "wallet.card-charge-requested.v1", request), "wallet-activity", CancellationToken.None);
        var unknown = await Consumer(provider).DispatchAsync(Message(provider, "wallet.something-new.v1", request), "wallet-activity", CancellationToken.None);

        Assert.Equal(DispatchOutcome.UnknownEvent, known);
        Assert.Equal(DispatchOutcome.UnknownEvent, unknown);
        await store.DidNotReceiveWithAnyArgs().AppendAsync(default!, default);
    }

    [Fact]
    public async Task While_the_store_is_down_the_consumer_waits_and_tries_again()
    {
        var store = Store();
        store.AppendAsync(Arg.Any<IReadOnlyList<WalletActivityEntry>>(), Arg.Any<CancellationToken>())
            .Returns(
                _ => throw new WalletActivityStoreUnavailableException("no host"),
                _ => throw new WalletActivityStoreUnavailableException("no host"),
                _ => Task.CompletedTask);
        await using var provider = Services(store);
        var @event = new WalletOpenedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), "BDT");

        var outcome = await Consumer(provider).DispatchAsync(Message(provider, "wallet.opened.v1", @event), "wallet-activity", CancellationToken.None);

        Assert.Equal(DispatchOutcome.Handled, outcome);
        await store.ReceivedWithAnyArgs(3).AppendAsync(default!, default);
    }

    [Fact]
    public async Task Any_other_failure_throws_so_the_transport_retries_then_dead_letters_it()
    {
        var store = Store();
        store.AppendAsync(Arg.Any<IReadOnlyList<WalletActivityEntry>>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("bug"));
        await using var provider = Services(store);
        var message = Message(provider, "wallet.opened.v1", new WalletOpenedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), "BDT"));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Consumer(provider).DispatchAsync(message, "wallet-activity", CancellationToken.None));
        await store.ReceivedWithAnyArgs(1).AppendAsync(default!, default);
    }

    [Fact]
    public async Task A_stopping_worker_stops_waiting()
    {
        var store = Store();
        store.AppendAsync(Arg.Any<IReadOnlyList<WalletActivityEntry>>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new WalletActivityStoreUnavailableException("no host"));
        await using var provider = Services(store);
        using var stopping = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var message = Message(provider, "wallet.opened.v1", new WalletOpenedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), "BDT"));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Consumer(provider).DispatchAsync(message, "wallet-activity", stopping.Token));
    }

    [Fact]
    public void Driver_timeouts_and_missing_replicas_are_transient_and_query_errors_are_not()
    {
        Assert.True(ScyllaWalletActivityStore.IsTransient(new NoHostAvailableException(new Dictionary<System.Net.IPEndPoint, Exception>())));
        Assert.True(ScyllaWalletActivityStore.IsTransient(new UnavailableException(ConsistencyLevel.LocalQuorum, 2, 1)));
        Assert.True(ScyllaWalletActivityStore.IsTransient(new OperationTimedOutException(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 9042), 5000)));
        Assert.False(ScyllaWalletActivityStore.IsTransient(new InvalidQueryException("unknown column")));
    }

    // ---- registration ----------------------------------------------------------------------------

    [Fact]
    public void The_feed_is_off_by_default_and_runs_no_second_consumer()
    {
        using var provider = Host(new Dictionary<string, string?>());

        Assert.IsType<DisabledWalletActivityStore>(provider.GetRequiredService<IWalletActivityStore>());
        Assert.Equal(["wallet"], ConsumerGroups(provider));
    }

    [Fact]
    public void Turned_on_it_reads_ScyllaDB_and_projects_in_its_own_consumer_group()
    {
        using var provider = Host(new Dictionary<string, string?>
        {
            ["WalletActivity:Enabled"] = "true",
            ["WalletActivity:ContactPoints:0"] = "scylla",
        });

        Assert.IsType<ScyllaWalletActivityStore>(provider.GetRequiredService<IWalletActivityStore>());
        Assert.Equal(["wallet", "wallet-activity"], ConsumerGroups(provider));
    }

    [Fact]
    public void Without_consumers_no_projection_runs_even_with_the_feed_on()
    {
        using var provider = Host(new Dictionary<string, string?>
        {
            ["WalletActivity:Enabled"] = "true",
            ["Messaging:Consumer:Enabled"] = "false",
        });

        Assert.Empty(ConsumerGroups(provider));
    }

    // ---- schema ----------------------------------------------------------------------------------

    [Fact]
    public void The_schema_matches_the_cql_file_scylla_init_applies()
    {
        var file = Path.Combine(RepositoryRoot(), "devops", "scylla", "wallet-activity.cql");
        var statements = Normalize(string.Join("\n",
                File.ReadAllLines(file).Where(line => !line.TrimStart().StartsWith("--", StringComparison.Ordinal))))
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        Assert.Equal(WalletActivitySchema.CreateTables("wallet_activity").Select(Normalize), statements);
    }

    [Fact]
    public void The_keyspace_uses_network_topology_replication()
    {
        Assert.Equal(
            "CREATE KEYSPACE IF NOT EXISTS wallet_activity WITH replication = {'class': 'NetworkTopologyStrategy', 'datacenter1': 3}",
            WalletActivitySchema.CreateKeyspace("wallet_activity", "datacenter1", 3));
    }

    // ---- helpers ---------------------------------------------------------------------------------

    private static IWalletActivityStore Store()
    {
        var store = Substitute.For<IWalletActivityStore>();
        store.IsEnabled.Returns(true);
        return store;
    }

    private static ServiceProvider Services(IWalletActivityStore store)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMetrics();
        services.AddApplications();
        services.AddSingleton(store);
        services.AddEventBus(bus => bus.AddEventsFromAssembly(typeof(WalletTopics).Assembly));
        services.AddOptions<WalletActivityOptions>().Configure(options =>
        {
            options.Consumer.UnavailableBackoff = TimeSpan.FromMilliseconds(10);
            options.Consumer.MaxUnavailableBackoff = TimeSpan.FromMilliseconds(20);
        });
        services.AddSingleton<WalletActivityMetrics>();
        services.AddSingleton<WalletActivityConsumer>();
        return services.BuildServiceProvider();
    }

    private static WalletActivityConsumer Consumer(IServiceProvider provider) => provider.GetRequiredService<WalletActivityConsumer>();

    private static IncomingMessage Message(IServiceProvider provider, string eventName, IntegrationEvent @event) => new(
        WalletTopics.WalletEvents,
        Guid.NewGuid().ToString(),
        provider.GetRequiredService<IEventSerializer>().Serialize(@event, @event.GetType()),
        new Dictionary<string, string> { [EventHeaders.EventName] = eventName });

    private static ServiceProvider Host(Dictionary<string, string?> settings)
    {
        settings["ConnectionStrings:WalletConnection"] = "Host=localhost;Database=wallet";
        settings["ConnectionStrings:Kafka"] = "localhost:9092";
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddApplications();
        services.AddWalletInfrastructureServices(configuration);
        services.AddWalletConsumers(configuration);
        return services.BuildServiceProvider();
    }

    private static List<string> ConsumerGroups(IServiceProvider provider) =>
        [.. provider.GetServices<IHostedService>().OfType<KafkaConsumerService>().Select(consumer => consumer.GroupId).Order()];

    private static string Normalize(string cql) => Whitespace().Replace(cql, " ").Replace("( ", "(", StringComparison.Ordinal)
        .Replace(" )", ")", StringComparison.Ordinal).Trim().TrimEnd(';');

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "devops", "scylla")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("devops/scylla not found above the test output folder.");
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
