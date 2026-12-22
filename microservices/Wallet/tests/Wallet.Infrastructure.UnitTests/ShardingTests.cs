using Mehedi.Core.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Wallet.Application.Abstractions;
using Wallet.Application.IntegrationEvents;
using Wallet.Application.Sharding;
using Wallet.Domain.Customers;
using Wallet.Domain.Ledger;
using Wallet.Domain.TopUps;
using Wallet.Domain.Wallets;
using Wallet.Infrastructure.Persistence;
using Wallet.Infrastructure.Sharding;

namespace Wallet.Infrastructure.UnitTests;

/// <summary>The shard map, the shard session's one-shard-per-unit-of-work rule and the vshard stamp of new rows (S0).</summary>
public sealed class ShardingTests
{
    [Fact]
    public void Without_a_map_there_is_one_shard_named_wallet_with_all_64()
    {
        var map = ShardMap.FromConfiguration(Configuration(new()
        {
            ["ConnectionStrings:WalletConnection"] = "Host=primary;Database=wallet",
            ["ConnectionStrings:WalletReadConnection"] = "Host=standby;Database=wallet",
        }), "WalletConnection", "WalletReadConnection");

        var shard = Assert.Single(map.Shards);
        Assert.Equal("wallet", shard.Name);
        Assert.Equal("Host=primary;Database=wallet", shard.ConnectionString);
        Assert.Equal("Host=standby;Database=wallet", shard.QueryConnectionString);
        Assert.Same(shard, map.Legacy);
        Assert.All(Enumerable.Range(0, VirtualShard.Count), value => Assert.Same(shard, map[VirtualShard.Restore(value)]));
        Assert.True(map.ShareAPhysicalShard(Guid.NewGuid(), Guid.NewGuid()));
    }

    [Fact]
    public void A_map_puts_each_virtual_shard_on_one_physical_shard()
    {
        var map = ShardMap.FromConfiguration(Configuration(new()
        {
            ["Wallet:Sharding:Version"] = "3",
            ["Wallet:Sharding:LegacyShard"] = "wallet_02",
            ["Wallet:Sharding:Shards:0:Name"] = "wallet_01",
            ["Wallet:Sharding:Shards:0:VShards"] = "0-15, 48-63",
            ["Wallet:Sharding:Shards:0:ConnectionStringName"] = "WalletConnection",
            ["Wallet:Sharding:Shards:1:Name"] = "wallet_02",
            ["Wallet:Sharding:Shards:1:VShards"] = "16-47",
            ["Wallet:Sharding:Shards:1:ConnectionString"] = "Host=two;Database=wallet",
            ["Wallet:Sharding:Shards:1:ReadConnectionString"] = "Host=two;Database=wallet",
            ["ConnectionStrings:WalletConnection"] = "Host=one;Database=wallet",
        }), "WalletConnection", "WalletReadConnection");

        Assert.Equal(3, map.Version);
        Assert.Equal(["wallet_01", "wallet_02"], map.Shards.Select(shard => shard.Name));
        Assert.Equal("wallet_02", map.Legacy.Name);
        Assert.Equal("wallet_01", map[VirtualShard.Restore(15)].Name);
        Assert.Equal("wallet_02", map[VirtualShard.Restore(16)].Name);
        Assert.Equal("wallet_02", map[VirtualShard.Restore(47)].Name);
        Assert.Equal("wallet_01", map[VirtualShard.Restore(48)].Name);
        Assert.Equal("Host=one;Database=wallet", map.Find("wallet_01")!.ConnectionString);
        Assert.Null(map.Find("wallet_02")!.ReadConnectionString); // the same as the primary: no standby
        Assert.Null(map.Find("wallet_03"));

        var (one, two) = (CustomerOn(map, "wallet_01"), CustomerOn(map, "wallet_02"));
        Assert.False(map.ShareAPhysicalShard(one, two));
        Assert.True(map.ShareAPhysicalShard(one, CustomerOn(map, "wallet_01")));
    }

    [Theory]
    [InlineData("Wallet_01", "0-63", "1 to 40 of a-z")]
    [InlineData("wallet_01", "0-62", "virtual shards 63 are on no shard")]
    [InlineData("wallet_01", "0-63,5", "virtual shard 5 is on both")]
    [InlineData("wallet_01", "0-64", "not a virtual shard or range")]
    [InlineData("wallet_01", "9-3", "not a virtual shard or range")]
    [InlineData("wallet_01", "a-b", "not a virtual shard or range")]
    public void A_map_that_is_not_valid_stops_the_start(string name, string vshards, string reason)
    {
        var configuration = Configuration(new()
        {
            ["Wallet:Sharding:Shards:0:Name"] = name,
            ["Wallet:Sharding:Shards:0:VShards"] = vshards,
            ["Wallet:Sharding:Shards:0:ConnectionString"] = "Host=one",
        });

        var refused = Assert.Throws<InvalidOperationException>(() =>
            ShardMap.FromConfiguration(configuration, "WalletConnection", "WalletReadConnection"));
        Assert.Contains(reason, refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_shard_without_a_connection_or_an_unknown_legacy_shard_stops_the_start()
    {
        Assert.Throws<InvalidOperationException>(() => ShardMap.FromConfiguration(Configuration(new()
        {
            ["Wallet:Sharding:Shards:0:Name"] = "wallet_01",
            ["Wallet:Sharding:Shards:0:VShards"] = "0-63",
            ["Wallet:Sharding:Shards:0:ConnectionStringName"] = "Missing",
        }), "WalletConnection", "WalletReadConnection"));

        Assert.Throws<InvalidOperationException>(() => ShardMap.FromConfiguration(Configuration(new()
        {
            ["Wallet:Sharding:LegacyShard"] = "elsewhere",
            ["Wallet:Sharding:Shards:0:Name"] = "wallet_01",
            ["Wallet:Sharding:Shards:0:VShards"] = "0-63",
            ["Wallet:Sharding:Shards:0:ConnectionString"] = "Host=one",
        }), "WalletConnection", "WalletReadConnection"));
    }

    [Fact]
    public void A_unit_of_work_stays_on_the_shard_it_was_routed_to()
    {
        var map = TwoShards();
        using var session = new ShardSession(map);
        Assert.Equal("wallet_01", session.Current.Name); // nothing routed: the legacy shard
        Assert.False(session.IsRouted);

        var two = ShardKey.ForCustomer(CustomerOn(map, "wallet_02"));
        session.Route(two);
        Assert.Equal("wallet_02", session.Current.Name);
        Assert.Equal("Host=two;Database=wallet", session.WriteConnection.ConnectionString);

        session.Route(two); // the same shard again is fine
        session.Route(ShardKey.Unknown); // so is a key that does not say: it keeps the shard
        session.Route(ShardKey.ForId(Guid.CreateVersion7()));
        Assert.Equal("wallet_02", session.Current.Name);

        Assert.Throws<ShardRoutingException>(() => session.Route(ShardKey.ForCustomer(CustomerOn(map, "wallet_01"))));
        Assert.Equal("wallet_02", session.Current.Name);
    }

    [Fact]
    public void An_id_from_before_sharding_goes_to_the_legacy_shard()
    {
        var map = TwoShards();
        using var session = new ShardSession(map);

        session.Route(ShardKey.ForId(Guid.CreateVersion7()));

        Assert.True(session.IsRouted);
        Assert.Equal("wallet_01", session.Current.Name);
        Assert.Throws<ShardRoutingException>(() => session.Route(ShardKey.ForCustomer(CustomerOn(map, "wallet_02"))));
    }

    [Fact]
    public async Task New_rows_are_stamped_with_their_customers_virtual_shard()
    {
        await using var store = new TestWriteStore(new WalletIntegrationEventMapper());
        await using var scope = store.CreateScope();
        var services = scope.ServiceProvider;
        var customerId = Guid.NewGuid();
        var shard = VirtualShard.Of(customerId);
        var clock = TimeProvider.System;

        var customer = VerifiedCustomer.Record(customerId, DateTime.UtcNow);
        services.GetRequiredService<IVerifiedCustomerRepository>().Add(customer);
        var wallet = WalletAccount.Open(ShardedId.New(shard, clock), customerId, clock);
        services.GetRequiredService<IWalletRepository>().Add(wallet);
        var topUp = TopUp.Request(ShardedId.New(shard, clock), wallet, Money.Of(5_000), clock);
        services.GetRequiredService<ITopUpRepository>().Add(topUp);
        services.GetRequiredService<IIdempotencyStore>().Add(IdempotencyRecord.Completed(
            $"top-up:{wallet.Id}:k1", "hash", topUp.Id, 202, "{}", DateTime.UtcNow, TimeSpan.FromHours(24)));
        await services.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

        var settlement = topUp.Complete(wallet, Money.Of(5_000), "card-1", clock);
        services.GetRequiredService<ILedger>().Append(settlement.Posting!);
        await services.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

        var context = services.GetRequiredService<WalletDbContext>();
        var expected = (short)shard.Value;
        Assert.Equal(expected, VShard(context, customer));
        Assert.Equal(expected, VShard(context, wallet));
        Assert.Equal(expected, VShard(context, topUp));
        var lines = await context.Set<LedgerEntry>().Where(line => line.PostingId == settlement.Posting!.Id).ToListAsync();
        Assert.Equal(2, lines.Count); // the wallet's line and the card gateway's: both on the wallet's shard
        Assert.All(lines, line => Assert.Equal(expected, VShard(context, line)));
        var key = await context.Set<IdempotencyRecord>().SingleAsync();
        Assert.Equal(expected, VShard(context, key));
    }

    [Fact]
    public async Task A_row_whose_shard_cannot_be_told_is_refused()
    {
        await using var store = new TestWriteStore(new WalletIntegrationEventMapper());
        await using var scope = store.CreateScope();
        scope.ServiceProvider.GetRequiredService<IIdempotencyStore>().Add(IdempotencyRecord.Completed(
            "no-wallet-in-it", "hash", Guid.NewGuid(), 201, "{}", DateTime.UtcNow, TimeSpan.FromHours(24)));

        await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync());
    }

    private static short VShard(WalletDbContext context, object entity) =>
        (short)context.Entry(entity).Property(VirtualShardColumn.Property).CurrentValue!;

    private static ShardMap TwoShards() => ShardMap.FromConfiguration(Configuration(new()
    {
        ["Wallet:Sharding:Shards:0:Name"] = "wallet_01",
        ["Wallet:Sharding:Shards:0:VShards"] = "0-31",
        ["Wallet:Sharding:Shards:0:ConnectionString"] = "Host=one;Database=wallet",
        ["Wallet:Sharding:Shards:1:Name"] = "wallet_02",
        ["Wallet:Sharding:Shards:1:VShards"] = "32-63",
        ["Wallet:Sharding:Shards:1:ConnectionString"] = "Host=two;Database=wallet",
    }), "WalletConnection", "WalletReadConnection");

    private static Guid CustomerOn(ShardMap map, string shard)
    {
        while (true)
        {
            var customerId = Guid.NewGuid();
            if (map.OfCustomer(customerId).Name == shard)
            {
                return customerId;
            }
        }
    }

    private static IConfiguration Configuration(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();
}
