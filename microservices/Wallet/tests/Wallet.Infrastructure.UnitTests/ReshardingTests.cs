using Microsoft.Extensions.Configuration;
using Wallet.Application.Sharding;
using Wallet.Infrastructure.Sharding;
using Wallet.Infrastructure.Sharding.Resharding;

namespace Wallet.Infrastructure.UnitTests;

/// <summary>S3: the catalog's map document, frozen virtual shards, the session's write guard and the tool's command line.</summary>
public sealed class ReshardingTests
{
    [Fact]
    public void A_map_document_round_trips_and_moves_and_freezes_virtual_shards()
    {
        var map = TwoShards(one: "0-63", two: "");
        var document = map.ToDocument();
        Assert.Equal("0-63", document.Shards["wallet_01"]);
        Assert.Equal(string.Empty, document.Shards["wallet_02"]);

        var frozen = ShardMapDocument.FromJson(document.Freeze([32, 33, 34], frozen: true).ToJson());
        var moved = frozen.Assign(ShardMap.Parse("32-47"), "wallet_02");
        Assert.Equal("0-31,48-63", moved.Shards["wallet_01"]);
        Assert.Equal("32-47", moved.Shards["wallet_02"]);
        Assert.Equal("32-34", moved.Frozen);

        var next = map.With(3, moved);
        Assert.Equal(3, next.Version);
        Assert.Same(map.Find("wallet_02"), next[VirtualShard.Restore(40)]);
        Assert.True(next.IsFrozen(VirtualShard.Restore(33)));
        Assert.False(next.IsFrozen(VirtualShard.Restore(35)));
        Assert.True(next.AnyFrozen);
        Assert.Equal([.. Enumerable.Range(32, 16).Select(value => (short)value)], next.OwnedBy(next.Find("wallet_02")!));
        Assert.Null(map.OwnedBy(map.Find("wallet_01")!)); // all 64: no filter
        Assert.Empty(map.OwnedBy(map.Find("wallet_02")!)!);
        Assert.Equal(string.Empty, next.With(4, moved.Freeze(ShardMap.Parse("32-34"), frozen: false)).ToDocument().Frozen);
    }

    [Fact]
    public void A_document_that_leaves_a_virtual_shard_on_no_shard_or_names_an_unknown_one_is_refused()
    {
        var map = TwoShards(one: "0-31", two: "32-63");
        Assert.Throws<InvalidOperationException>(() => map.With(3, new ShardMapDocument { Shards = new() { ["wallet_01"] = "0-31" } }));
        Assert.Throws<InvalidOperationException>(() => map.With(3, new ShardMapDocument { Shards = new() { ["wallet_01"] = "0-31", ["wallet_09"] = "32-63" } }));
    }

    [Fact]
    public void Two_customers_share_the_fast_path_only_while_neither_is_frozen()
    {
        var map = TwoShards(one: "0-63", two: "");
        var one = Customer(3);
        var other = Customer(40);
        Assert.True(map.ShareAPhysicalShard(one, other));

        var frozen = map.With(3, map.ToDocument().Freeze([40], frozen: true));
        Assert.False(frozen.ShareAPhysicalShard(one, other));
        Assert.True(frozen.ShareAPhysicalShard(one, Customer(5)));
    }

    [Fact]
    public void A_session_refuses_a_change_of_a_frozen_virtual_shard_and_of_one_its_shard_does_not_hold()
    {
        var map = TwoShards(one: "0-31", two: "32-63");
        var maps = new ShardMapSource(map);
        maps.Apply(3, map.ToDocument().Freeze([5], frozen: true));
        using var session = new ShardSession(maps, NoLegacyIdLocator.Instance);
        session.Route(ShardKey.ForCustomer(Customer(4)));

        session.EnsureWritable([4]);
        var frozen = Assert.Throws<ShardFrozenException>(() => session.EnsureWritable([4, 5]));
        Assert.Equal(5, frozen.VirtualShard);
        Assert.Throws<ShardRoutingException>(() => session.EnsureWritable([40]));
    }

    [Fact]
    public void A_session_takes_the_newest_map_when_it_is_routed_and_keeps_it_after()
    {
        var map = TwoShards(one: "0-63", two: "");
        var maps = new ShardMapSource(map);
        using var session = new ShardSession(maps, NoLegacyIdLocator.Instance);
        maps.Apply(3, map.ToDocument().Assign([40], "wallet_02"));

        session.Route(ShardKey.ForCustomer(Customer(40)));
        Assert.Equal(("wallet_02", 3), (session.Current.Name, session.Map.Version));

        maps.Apply(4, maps.Current.ToDocument().Assign([40], "wallet_01"));
        Assert.Equal(3, session.Map.Version); // one unit of work, one map
        Assert.Equal([(short)40], session.VisibleVShards);
    }

    [Fact]
    public void The_command_line_takes_the_arguments_after_the_switch()
    {
        Assert.True(ReshardCommandLine.TryParse(
            ["--environment", "Docker", "--reshard", "move", "--vshards", "32-35,40", "--to", "wallet_02", "--until", "fenced", "--drain-timeout", "5"],
            out var request, out var host));
        Assert.Equal(["--environment", "Docker"], host);
        Assert.Equal("move", request!.Verb);
        Assert.Equal([32, 33, 34, 35, 40], request.VirtualShards);
        Assert.Equal(("wallet_02", MoveState.Fenced, TimeSpan.FromSeconds(5)), (request.To, request.StopAt, request.Timeouts.Drain));
        Assert.Equal(MoveState.Copied, ReshardCommandLine.Parse(["copy"]).StopAt);
        Assert.Equal(MoveState.Live, ReshardCommandLine.Parse(["flip"]).StopAt);
        Assert.Equal(MoveState.Done, ReshardCommandLine.Parse(["move"]).StopAt);

        Assert.False(ReshardCommandLine.TryParse(["--migrate"], out _, out _));
        Assert.Throws<ArgumentException>(() => ReshardCommandLine.Parse(["teleport"]));
        Assert.Throws<ArgumentException>(() => ReshardCommandLine.Parse(["move", "--vshards"]));
        Assert.Throws<ArgumentException>(() => ReshardCommandLine.Parse(["move", "--until", "nowhere"]));
        Assert.Throws<ArgumentException>(() => ReshardCommandLine.Parse(["move", "--copy-timeout", "-1"]));
    }

    private static Guid Customer(int virtualShard)
    {
        while (true)
        {
            var customerId = Guid.NewGuid();
            if (VirtualShard.Of(customerId).Value == virtualShard)
            {
                return customerId;
            }
        }
    }

    private static ShardMap TwoShards(string one, string two) => ShardMap.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Wallet:Sharding:Shards:0:Name"] = "wallet_01",
        ["Wallet:Sharding:Shards:0:VShards"] = one,
        ["Wallet:Sharding:Shards:0:ConnectionString"] = "Host=one;Database=wallet",
        ["Wallet:Sharding:Shards:1:Name"] = "wallet_02",
        ["Wallet:Sharding:Shards:1:VShards"] = two,
        ["Wallet:Sharding:Shards:1:ConnectionString"] = "Host=two;Database=wallet",
    }).Build(), "WalletConnection", "WalletReadConnection");
}
