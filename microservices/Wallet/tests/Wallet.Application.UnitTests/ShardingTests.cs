using System.IO.Hashing;
using Mehedi.Application.SharedKernel.Responses;
using Wallet.Application.Abstractions.ReadConsistency;
using Wallet.Application.IntegrationEvents;
using Wallet.Application.Sharding;
using Wallet.Application.UseCases.Wallets.Commands;

namespace Wallet.Application.UnitTests;

/// <summary>
/// The shard key function, the ids that carry their shard, the message-key routing and the shard-stamped read token
/// (docs/design/11-postgres-sharding-plan.md, S0).
/// </summary>
public sealed class ShardingTests
{
    // Golden values: xxHash64 (seed 0) of the UUID's 16 bytes as written (RFC 9562 order), computed by an independent
    // implementation of the algorithm. Never change them: every stored row's vshard was computed this way.
    [Theory]
    [InlineData("00000000-0000-0000-0000-000000000000", 0xaf09f71516247c32UL, 50)]
    [InlineData("6b1d2c8e-0f4a-4c3e-9a51-2f7d1e0b9c44", 0x7dd9fe1c670092ccUL, 12)]
    [InlineData("0193c1a2-7f3e-7c41-9d0a-5b2e8f1c4a77", 0xf9c943081c0261e7UL, 39)]
    [InlineData("ffffffff-ffff-ffff-ffff-ffffffffffff", 0xa721445d6a57c444UL, 4)]
    [InlineData("01234567-89ab-cdef-0123-456789abcdef", 0x2c0239c4572445f1UL, 49)]
    public void The_virtual_shard_of_a_customer_is_xxhash64_of_its_uuid_bytes_mod_64(string customer, ulong hash, int shard)
    {
        var customerId = Guid.Parse(customer);
        Span<byte> bytes = stackalloc byte[16];
        customerId.TryWriteBytes(bytes, bigEndian: true, out _);

        Assert.Equal(hash, XxHash64.HashToUInt64(bytes));
        Assert.Equal(shard, VirtualShard.Of(customerId).Value);
    }

    [Fact]
    public void Customers_spread_over_all_64_virtual_shards()
    {
        var counts = new int[VirtualShard.Count];
        for (var i = 0; i < 64_000; i++)
        {
            counts[VirtualShard.Of(Guid.NewGuid()).Value]++;
        }

        // 1,000 expected per shard; a uniform hash stays well inside ±25 %.
        Assert.All(counts, count => Assert.InRange(count, 750, 1_250));
    }

    [Fact]
    public void A_sharded_id_carries_its_shard_and_is_a_time_ordered_uuid_v8()
    {
        var clock = new FixedTimeProvider();
        for (var value = 0; value < VirtualShard.Count; value++)
        {
            var shard = VirtualShard.Restore(value);
            var id = ShardedId.New(shard, clock);

            Assert.Equal(8, id.Version);
            Assert.Equal(0b10, id.Variant >> 2);
            Assert.True(ShardedId.TryGetShard(id, out var inside));
            Assert.Equal(shard, inside);
            Assert.Equal(clock.GetUtcNow().ToUnixTimeMilliseconds(), UnixMilliseconds(id));
        }

        var earlier = ShardedId.New(VirtualShard.Restore(63), clock);
        var later = ShardedId.New(VirtualShard.Restore(0), new FixedTimeProvider(clock.GetUtcNow().AddMilliseconds(1)));
        Assert.True(string.CompareOrdinal(earlier.ToString(), later.ToString()) < 0, "ids sort by time, whatever their shard");
    }

    [Fact]
    public void Ids_from_before_sharding_carry_no_shard()
    {
        Assert.False(ShardedId.TryGetShard(Guid.CreateVersion7(), out _));
        Assert.False(ShardedId.TryGetShard(Guid.NewGuid(), out _));
        Assert.False(ShardedId.TryGetShard(Guid.Empty, out _));
        Assert.Null(ShardKey.ForId(Guid.CreateVersion7()).Shard);
        Assert.Null(ShardKey.Unknown.Shard);
    }

    [Fact]
    public void A_shard_key_names_the_customers_shard_or_the_one_inside_an_id()
    {
        var customerId = Guid.NewGuid();
        var shard = VirtualShard.Of(customerId);

        Assert.Equal(shard, ShardKey.ForCustomer(customerId).Shard);
        Assert.Equal(shard, ShardKey.ForId(ShardedId.New(shard, TimeProvider.System)).Shard);
        Assert.Throws<ArgumentOutOfRangeException>(() => VirtualShard.Restore(64));
        Assert.Throws<ArgumentOutOfRangeException>(() => VirtualShard.Restore(-1));
    }

    [Fact]
    public void A_consumed_message_routes_by_its_key()
    {
        var customerId = Guid.NewGuid();
        var transferId = ShardedId.New(VirtualShard.Restore(17), TimeProvider.System);

        Assert.Equal(VirtualShard.Of(customerId), WalletTopics.ShardKeyOf(WalletTopics.KycCustomers, customerId.ToString()).Shard);
        Assert.Equal(17, WalletTopics.ShardKeyOf(WalletTopics.ScreeningResults, transferId.ToString()).Shard?.Value);
        Assert.Null(WalletTopics.ShardKeyOf(WalletTopics.PayoutResults, Guid.CreateVersion7().ToString()).Shard);
        Assert.Null(WalletTopics.ShardKeyOf(WalletTopics.PayoutResults, "not-a-uuid").Shard);
    }

    [Fact]
    public async Task The_routing_behavior_routes_a_routed_request_before_its_handler()
    {
        var scope = new RecordingScope();
        var customerId = Guid.NewGuid();
        var behavior = new ShardRoutingBehavior<OpenWalletCommand, Result<Guid>>(scope);
        var handled = false;

        await behavior.Handle(new OpenWalletCommand(customerId, DateTime.UtcNow), () =>
        {
            handled = scope.Routed.Count == 1;
            return Task.FromResult(Result<Guid>.Success(Guid.Empty));
        }, CancellationToken.None);

        Assert.True(handled);
        Assert.Equal(VirtualShard.Of(customerId), Assert.Single(scope.Routed).Shard);
    }

    [Theory]
    [InlineData("wallet:16/B374D848", "wallet", "16/B374D848")]
    [InlineData("wallet_01:0/1", "wallet_01", "0/1")]
    [InlineData("0/16B3748", null, "0/16B3748")]
    public void A_read_position_may_name_the_shard_that_wrote_it(string token, string? shard, string lsn)
    {
        Assert.True(ReadPosition.TryParse(token, out var position));
        Assert.Equal(shard, position!.Shard);
        Assert.Equal(lsn, position.Value);
        Assert.Equal(token, position.Token);
    }

    [Theory]
    [InlineData("Wallet:0/1")]
    [InlineData(":0/1")]
    [InlineData("wallet:")]
    [InlineData("a:b:0/1")]
    [InlineData("wallet :0/1")]
    [InlineData("wallet:0/1'; --")]
    [InlineData("shard_name_that_is_much_too_long_for_a_token:0/1")]
    public void A_shard_prefix_is_only_a_lower_case_name(string token) =>
        Assert.False(ReadPosition.TryParse(token, out _));

    [Fact]
    public void A_write_position_is_stamped_with_its_shard()
    {
        Assert.True(ReadPosition.TryParse("0/1A", out var position));

        Assert.Equal("wallet_01:0/1A", position!.OnShard("wallet_01").Token);
        Assert.Throws<ArgumentException>(() => position.OnShard("Not A Shard"));
    }

    private static long UnixMilliseconds(Guid id)
    {
        Span<byte> bytes = stackalloc byte[16];
        id.TryWriteBytes(bytes, bigEndian: true, out _);
        long milliseconds = 0;
        for (var i = 0; i < 6; i++)
        {
            milliseconds = (milliseconds << 8) | bytes[i];
        }

        return milliseconds;
    }

    private sealed class RecordingScope : IShardScope
    {
        public List<ShardKey> Routed { get; } = [];

        public ValueTask RouteAsync(ShardKey key, CancellationToken cancellationToken)
        {
            Routed.Add(key);
            return ValueTask.CompletedTask;
        }
    }
}
