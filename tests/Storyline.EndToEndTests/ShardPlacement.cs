using System.IO.Hashing;

namespace Storyline.EndToEndTests;

/// <summary>
/// Where Wallet keeps a customer (docs/design/11-postgres-sharding-plan.md, section 3), recomputed from the outside so
/// the storyline can pick customers on either shard: the virtual shard is xxHash64 of the customer id's 16 bytes in RFC
/// 9562 order, mod 64; the overlay "shard" puts 0-31 on the physical shard "wallet" and 32-63 on "wallet_02". A wallet
/// id made since sharding (UUIDv8) carries its virtual shard in the 6 bits after the version.
/// </summary>
public static class ShardPlacement
{
    public const int VirtualShards = 64;

    /// <summary>The first virtual shard of the second physical shard in the overlay's map (32 + 32).</summary>
    public const int SecondShardFrom = 32;

    public static int VirtualShardOf(Guid customerId)
    {
        Span<byte> bytes = stackalloc byte[16];
        customerId.TryWriteBytes(bytes, bigEndian: true, out _);
        return (int)(XxHash64.HashToUInt64(bytes) % VirtualShards);
    }

    /// <summary>The physical shard of the overlay's map: "wallet" or "wallet_02".</summary>
    public static string PhysicalShardOf(Guid customerId) => PhysicalShard(VirtualShardOf(customerId));

    public static string PhysicalShard(int virtualShard) => virtualShard < SecondShardFrom ? "wallet" : "wallet_02";

    /// <summary>The virtual shard inside a UUIDv8 id of Wallet's; null for an id that carries none.</summary>
    public static int? VirtualShardInId(Guid id)
    {
        Span<byte> bytes = stackalloc byte[16];
        id.TryWriteBytes(bytes, bigEndian: true, out _);
        return bytes[6] >> 4 == 8 && (bytes[8] & 0b1100_0000) == 0b1000_0000
            ? ((bytes[6] & 0b1111) << 2) | (bytes[7] >> 6)
            : null;
    }
}
