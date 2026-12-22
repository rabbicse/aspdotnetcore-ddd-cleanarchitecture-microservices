using System.Globalization;
using System.IO.Hashing;

namespace Wallet.Application.Sharding;

/// <summary>
/// One of Wallet's 64 virtual shards (docs/design/11-postgres-sharding-plan.md, section 3). The shard key is the
/// customer id: everything of one customer (the verified-customer copy, the wallet, its holds, ledger lines, top-ups,
/// withdrawals, the transfers it sends, the receipts of the transfers it receives, its idempotency keys) lives on the
/// customer's virtual shard, and the shard map puts each virtual shard on one physical database.
/// </summary>
/// <remarks>
/// The function is fixed forever: <c>xxHash64(the customer id's 16 bytes in RFC 9562 order, seed 0) mod 64</c>.
/// The bytes are the UUID as written (big-endian, what PostgreSQL's <c>uuid_send</c> returns), not .NET's
/// mixed-endian <see cref="Guid.ToByteArray()"/>, so any language computes the same shard; the SQL function
/// <c>wallet_vshard(uuid)</c> of migration <c>ShardReady</c> does, and a golden-value test pins both. Only the shard
/// map ever changes, never this function or <see cref="Count"/>.
/// </remarks>
public readonly record struct VirtualShard
{
    /// <summary>How many virtual shards there are: fixed forever (6 bits, embedded in every new id).</summary>
    public const int Count = 64;

    private VirtualShard(int value) => Value = value;

    /// <summary>0 to 63.</summary>
    public int Value { get; }

    /// <summary>The virtual shard of a customer (the shard key).</summary>
    public static VirtualShard Of(Guid customerId)
    {
        Span<byte> bytes = stackalloc byte[16];
        customerId.TryWriteBytes(bytes, bigEndian: true, out _);
        return new VirtualShard((int)(XxHash64.HashToUInt64(bytes) % Count));
    }

    /// <summary>A virtual shard read back from storage or from an id.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Not 0 to 63.</exception>
    public static VirtualShard Restore(int value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value, Count);
        return new VirtualShard(value);
    }

    public override string ToString() => Value.ToString("00", CultureInfo.InvariantCulture);
}
