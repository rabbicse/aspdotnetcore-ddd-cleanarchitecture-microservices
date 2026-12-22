using System.Diagnostics.Metrics;
using Cassandra;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Wallet.Application.Abstractions.Activity;
using Wallet.Application.IntegrationEvents;
using Wallet.Application.UseCases.Activity;
using Wallet.Infrastructure.Activity;

namespace Wallet.Infrastructure.IntegrationTests;

/// <summary>
/// One ScyllaDB node (the compose overlay's image) with the feed's schema: <see cref="ScyllaWalletActivityStore"/>'s
/// upserts, ordering and paging through the driver, across month partitions.
/// </summary>
public sealed class ScyllaFixture : IAsyncLifetime
{
    // WALLET_TEST_SCYLLA_IMAGE picks another image (for example one already pulled).
    private static readonly string Image =
        Environment.GetEnvironmentVariable("WALLET_TEST_SCYLLA_IMAGE") is { Length: > 0 } image ? image : "scylladb/scylla:2026.1.18";

    private IContainer? _container;
    private ServiceProvider? _services;

    public IWalletActivityStore Store => _services!.GetRequiredService<IWalletActivityStore>();

    public WalletActivityOptions Options { get; private set; } = new();

    public async Task InitializeAsync()
    {
        _container = new ContainerBuilder(Image)
            .WithCommand("--smp", "1", "--memory", "512M", "--overprovisioned", "1", "--developer-mode", "1")
            .WithPortBinding(9042, assignRandomHostPort: true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilCommandIsCompleted("cqlsh", "-e", "SELECT now() FROM system.local"))
            .Build();
        await _container.StartAsync();

        Options = new WalletActivityOptions
        {
            Enabled = true,
            ContactPoints = [_container.Hostname],
            Port = _container.GetMappedPublicPort(9042),
            ReadTimeout = TimeSpan.FromSeconds(20),
        };

        using (var cluster = Cluster.Builder().AddContactPoint(Options.ContactPoints[0]).WithPort(Options.Port).Build())
        {
            var session = await cluster.ConnectAsync();
            await session.ExecuteAsync(new SimpleStatement(WalletActivitySchema.CreateKeyspace("wallet_activity", "datacenter1", 1)));
            foreach (var table in WalletActivitySchema.CreateTables("wallet_activity"))
            {
                await session.ExecuteAsync(new SimpleStatement(table));
            }
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMetrics();
        services.AddSingleton(Microsoft.Extensions.Options.Options.Create(Options));
        services.AddSingleton<WalletActivityMetrics>();
        services.AddSingleton<ScyllaSession>();
        services.AddSingleton<IWalletActivityStore, ScyllaWalletActivityStore>();
        _services = services.BuildServiceProvider();
    }

    public async Task DisposeAsync()
    {
        if (_services is not null)
        {
            await _services.DisposeAsync();
        }

        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }
}

[Trait("Category", "Integration")]
public class ScyllaActivityStoreTests(ScyllaFixture scylla) : IClassFixture<ScyllaFixture>
{
    private static readonly DateTime December = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task The_same_event_projected_twice_is_one_row()
    {
        var wallet = Guid.NewGuid();
        var @event = new WalletToppedUpIntegrationEvent(wallet, Guid.NewGuid(), Guid.NewGuid(), 1_000, "BDT", 1_000) { OccurredOnUtc = December };
        var rows = WalletActivityProjection.EntriesFor(@event);

        await scylla.Store.AppendAsync(rows, CancellationToken.None);
        await scylla.Store.AppendAsync(rows, CancellationToken.None); // a redelivery, or a replay of the topic

        var page = await scylla.Store.ReadAsync(wallet, 50, null, CancellationToken.None);
        var entry = Assert.Single(page.Entries);
        Assert.Equal(rows[0], entry);
        Assert.Null(page.Next);
    }

    [Fact]
    public async Task Rows_come_newest_first_then_by_event_id_and_absent_values_stay_null()
    {
        var wallet = Guid.NewGuid();
        var sameTimeA = Entry(wallet, December, new Guid("00000000-0000-0000-0000-00000000000a"));
        var sameTimeB = Entry(wallet, December, new Guid("00000000-0000-0000-0000-00000000000b"));
        var older = Entry(wallet, December.AddHours(-1));
        var newer = Entry(wallet, December.AddHours(1)) with { ReasonCode = "card-declined", Kind = WalletActivityKind.TopUpDeclined, BalanceChange = 0 };

        await scylla.Store.AppendAsync([older, sameTimeB, newer, sameTimeA], CancellationToken.None);

        var page = await scylla.Store.ReadAsync(wallet, 10, null, CancellationToken.None);
        Assert.Equal([newer, sameTimeA, sameTimeB, older], page.Entries);
        Assert.Null(page.Entries[1].ReasonCode);
        Assert.Null(page.Entries[1].CounterpartyWalletId);
        Assert.Equal("card-declined", page.Entries[0].ReasonCode);
    }

    [Fact]
    public async Task Paging_walks_every_row_once_across_months()
    {
        var wallet = Guid.NewGuid();
        var all = new List<WalletActivityEntry>();
        foreach (var (month, count) in new[] { (new DateTime(2026, 10, 3, 0, 0, 0, DateTimeKind.Utc), 4), (new DateTime(2026, 11, 3, 0, 0, 0, DateTimeKind.Utc), 1), (December, 5) })
        {
            all.AddRange(Enumerable.Range(0, count).Select(i => Entry(wallet, month.AddMinutes(i))));
        }

        await scylla.Store.AppendAsync(all, CancellationToken.None);

        var expected = all.OrderByDescending(e => e.OccurredAt).ThenBy(e => e.EventId).ToList();
        foreach (var limit in new[] { 1, 3, 5, 10, 50 })
        {
            var read = new List<WalletActivityEntry>();
            WalletActivityPosition? from = null;
            var pages = 0;
            do
            {
                var page = await scylla.Store.ReadAsync(wallet, limit, from, CancellationToken.None);
                Assert.True(page.Entries.Count <= limit);
                read.AddRange(page.Entries);
                from = page.Next;
                Assert.True(++pages <= 20, "paging does not end");
            }
            while (from is not null);

            Assert.Equal(expected, read);
        }
    }

    [Fact]
    public async Task A_page_token_survives_the_round_trip_through_the_api_encoding()
    {
        var wallet = Guid.NewGuid();
        var rows = Enumerable.Range(0, 4).Select(i => Entry(wallet, December.AddSeconds(i))).ToList();
        await scylla.Store.AppendAsync(rows, CancellationToken.None);

        var first = await scylla.Store.ReadAsync(wallet, 2, null, CancellationToken.None);
        Assert.True(WalletActivityPageToken.TryDecode(WalletActivityPageToken.Encode(wallet, first.Next!), wallet, out var from));
        var second = await scylla.Store.ReadAsync(wallet, 2, from, CancellationToken.None);

        Assert.Equal(rows.OrderByDescending(r => r.OccurredAt).Skip(2), second.Entries);
    }

    [Fact]
    public async Task A_completed_transfer_shows_in_both_wallets()
    {
        var sender = Guid.NewGuid();
        var recipient = Guid.NewGuid();
        var @event = new TransferCompletedIntegrationEvent(Guid.NewGuid(), sender, Guid.NewGuid(), recipient, Guid.NewGuid(), 250, "BDT")
        {
            OccurredOnUtc = December,
        };

        await scylla.Store.AppendAsync(WalletActivityProjection.EntriesFor(@event), CancellationToken.None);

        var sent = Assert.Single((await scylla.Store.ReadAsync(sender, 10, null, CancellationToken.None)).Entries);
        var received = Assert.Single((await scylla.Store.ReadAsync(recipient, 10, null, CancellationToken.None)).Entries);
        Assert.Equal((WalletActivityKind.TransferSent, -250L, recipient), (sent.Kind, sent.BalanceChange, sent.CounterpartyWalletId));
        Assert.Equal((WalletActivityKind.TransferReceived, 250L, sender), (received.Kind, received.BalanceChange, received.CounterpartyWalletId));
    }

    [Fact]
    public async Task A_cursor_the_server_cannot_read_is_rejected()
    {
        var wallet = Guid.NewGuid();
        await scylla.Store.AppendAsync([Entry(wallet, December)], CancellationToken.None);

        await Assert.ThrowsAsync<InvalidActivityCursorException>(() => scylla.Store.ReadAsync(
            wallet, 10, new WalletActivityPosition(ActivityMonth.Of(December), [0xde, 0xad, 0xbe, 0xef]), CancellationToken.None));
    }

    [Fact]
    public async Task A_store_with_no_reachable_node_is_unavailable()
    {
        var options = new WalletActivityOptions
        {
            Enabled = true,
            ContactPoints = ["127.0.0.1"],
            Port = 1, // nothing listens
            ConnectTimeout = TimeSpan.FromSeconds(1),
        };
        await using var session = new ScyllaSession(Options.Create(options), NullLogger<ScyllaSession>.Instance);
        using var meters = new MeterFactory();
        var store = new ScyllaWalletActivityStore(session, new WalletActivityMetrics(meters));

        await Assert.ThrowsAsync<WalletActivityStoreUnavailableException>(() =>
            store.ReadAsync(Guid.NewGuid(), 10, null, CancellationToken.None));
    }

    private static WalletActivityEntry Entry(Guid wallet, DateTime at, Guid? eventId = null) => new(
        wallet, eventId ?? Guid.NewGuid(), at, WalletActivityKind.ToppedUp, Guid.NewGuid(), null, 100, 100, "BDT", null, null);

    private sealed class MeterFactory : IMeterFactory
    {
        private readonly List<Meter> _meters = [];

        public Meter Create(MeterOptions options)
        {
            var meter = new Meter(options);
            _meters.Add(meter);
            return meter;
        }

        public void Dispose() => _meters.ForEach(meter => meter.Dispose());
    }
}
