using System.Security.Cryptography;

namespace Wallet.Application.Sharding;

/// <summary>
/// The ids of Wallet's aggregates created since sharding (wallet, top-up, transfer, withdrawal): UUIDv8 (RFC 9562)
/// that carry their <see cref="VirtualShard"/>, so a message keyed by the id (<c>screening.results</c> by transfer id,
/// <c>partners.card-charge-results</c> by top-up id, <c>payout.results</c> by withdrawal id) or a request naming it
/// (<c>GET /api/transfers/{id}</c>) routes to its shard without a lookup.
/// </summary>
/// <remarks>
/// <para>Layout (big-endian bytes): 0–5 the Unix time in milliseconds, as in UUIDv7, so ids stay time-ordered and
/// B-tree inserts stay local; byte 6 the version (8) in the high nibble; the next 12 bits (low nibble of byte 6 and
/// byte 7) start with the 6-bit virtual shard, then 6 random bits; byte 8 the RFC variant (<c>10</c>) and 6 random
/// bits; bytes 9–15 random. 68 random bits per millisecond and shard.</para>
/// <para>Ids created before (UUIDv7, version 7) carry no shard: <see cref="TryGetShard"/> says so, and the router
/// sends them to the shard that held everything before the first move (all of them, until S3 moves one).</para>
/// </remarks>
public static class ShardedId
{
    /// <summary>The UUID version of a sharded id.</summary>
    public const int UuidVersion = 8;

    /// <summary>A new id on <paramref name="shard"/>, stamped with the clock's time.</summary>
    public static Guid New(VirtualShard shard, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        Span<byte> bytes = stackalloc byte[16];
        RandomNumberGenerator.Fill(bytes);

        var milliseconds = clock.GetUtcNow().ToUnixTimeMilliseconds();
        for (var i = 0; i < 6; i++)
        {
            bytes[i] = (byte)(milliseconds >> (8 * (5 - i)));
        }

        bytes[6] = (byte)((UuidVersion << 4) | (shard.Value >> 2));
        bytes[7] = (byte)(((shard.Value & 0b11) << 6) | (bytes[7] & 0b0011_1111));
        bytes[8] = (byte)(0b1000_0000 | (bytes[8] & 0b0011_1111));
        return new Guid(bytes, bigEndian: true);
    }

    /// <summary>The virtual shard inside <paramref name="id"/>; false for an id that is not a sharded id (made before).</summary>
    public static bool TryGetShard(Guid id, out VirtualShard shard)
    {
        Span<byte> bytes = stackalloc byte[16];
        id.TryWriteBytes(bytes, bigEndian: true, out _);
        if (bytes[6] >> 4 != UuidVersion || (bytes[8] & 0b1100_0000) != 0b1000_0000)
        {
            shard = default;
            return false;
        }

        shard = VirtualShard.Restore(((bytes[6] & 0b1111) << 2) | (bytes[7] >> 6));
        return true;
    }
}
