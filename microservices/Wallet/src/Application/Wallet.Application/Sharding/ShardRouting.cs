using Mehedi.Mediator;

namespace Wallet.Application.Sharding;

/// <summary>
/// What a request or a message is about, as far as routing goes: a customer (the shard key) or the id of one of its
/// aggregates. <see cref="Shard"/> is null for an id made before sharding (no shard inside it).
/// </summary>
public readonly record struct ShardKey
{
    private ShardKey(VirtualShard? shard, Guid? legacyId)
    {
        Shard = shard;
        LegacyId = legacyId;
    }

    /// <summary>The virtual shard, or null when the key does not say (an id from before sharding).</summary>
    public VirtualShard? Shard { get; }

    /// <summary>
    /// An id from before sharding (no shard inside it), which the shard scope looks up (S3: the rows of a moved virtual
    /// shard are no longer on the legacy shard); null otherwise.
    /// </summary>
    public Guid? LegacyId { get; }

    /// <summary>The customer's virtual shard.</summary>
    public static ShardKey ForCustomer(Guid customerId) => new(VirtualShard.Of(customerId), null);

    /// <summary>
    /// The shard inside an aggregate id (wallet, top-up, transfer, withdrawal); for an older id, the id itself, to be
    /// looked up (<see cref="LegacyId"/>).
    /// </summary>
    public static ShardKey ForId(Guid id) =>
        ShardedId.TryGetShard(id, out var shard) ? new(shard, null) : new(null, id == Guid.Empty ? null : id);

    /// <summary>Nothing known: the scope keeps its shard, or takes the one that holds the ids from before sharding.</summary>
    public static ShardKey Unknown => default;
}

/// <summary>
/// A request that routes itself: <see cref="ShardRoutingBehavior{TRequest,TResponse}"/> puts the request's scope on
/// the physical shard of <see cref="ShardKey"/> before the handler runs, so its unit of work commits on that shard.
/// </summary>
public interface IShardRouted
{
    ShardKey ShardKey { get; }
}

/// <summary>
/// The physical shard of the current scope (port; the infrastructure's shard session). One scope is one unit of work
/// on one physical shard: it is routed once, and every repository, the outbox and the inbox of the scope use it.
/// </summary>
public interface IShardScope
{
    /// <summary>
    /// Puts the scope on the physical shard of <paramref name="key"/>. An id from before sharding is looked up (where
    /// its virtual shard is since S3's moves); a key without a shard keeps the scope's shard if it has one, else takes
    /// the shard of the ids from before sharding.
    /// </summary>
    /// <exception cref="ShardRoutingException">The scope already works on another physical shard.</exception>
    ValueTask RouteAsync(ShardKey key, CancellationToken cancellationToken);
}

/// <summary>
/// A wallet that may live on another physical shard than the scope's (port): a transfer's recipient. A wallet on
/// the scope's shard is loaded into the unit of work (<see cref="RemoteWallet.IsLocal"/>); one elsewhere is read on
/// its shard and only looked at, never saved: what happens to it happens in the credit leg, on its own shard.
/// </summary>
public interface IWalletDirectory
{
    Task<RemoteWallet?> FindAsync(Guid walletId, CancellationToken cancellationToken);
}

/// <summary>A wallet found by <see cref="IWalletDirectory"/>, and whether it is in the scope's unit of work.</summary>
public sealed record RemoteWallet(Domain.Wallets.WalletAccount Wallet, bool IsLocal);

/// <summary>Where customers live (port; the shard map of the current scope).</summary>
public interface IShardTopology
{
    /// <summary>
    /// Whether both customers' wallets are in one physical database, so one transaction can post both. False while
    /// either one's virtual shard is frozen for a move (S3): the transfer then takes the two legs, and the leg of the
    /// frozen side waits for the move to finish.
    /// </summary>
    bool ShareAPhysicalShard(Guid customerId, Guid otherCustomerId);
}

/// <summary>
/// The virtual shard is frozen: it is being moved to another physical shard (S3, <c>wallet-reshard</c>), and nothing
/// may change it until the move has switched it over (seconds). The API answers <c>503</c> with <c>Retry-After</c>; a
/// consumer waits and retries; nothing was saved.
/// </summary>
public sealed class ShardFrozenException : InvalidOperationException
{
    public ShardFrozenException() : this("A virtual shard is being moved; retry shortly.") { }

    public ShardFrozenException(string message) : base(message) { }

    public ShardFrozenException(string message, Exception innerException) : base(message, innerException) { }

    /// <summary>The frozen virtual shard, when known.</summary>
    public int? VirtualShard { get; init; }

    /// <summary>How long a caller should wait before it retries.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(1);
}

/// <summary>A unit of work was asked to touch a second physical shard: a bug in the routing, never retried.</summary>
public sealed class ShardRoutingException : InvalidOperationException
{
    public ShardRoutingException() { }

    public ShardRoutingException(string message) : base(message) { }

    public ShardRoutingException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>
/// Routes every <see cref="IShardRouted"/> request before its handler (after validation). Requests that are not
/// routed (a scope a consumer or a sweep has already put on a shard) keep the scope's shard.
/// </summary>
public sealed class ShardRoutingBehavior<TRequest, TResponse>(IShardScope scope) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(next);
        if (request is IShardRouted routed)
        {
            await scope.RouteAsync(routed.ShardKey, cancellationToken).ConfigureAwait(false);
        }

        return await next().ConfigureAwait(false);
    }
}

/// <summary>
/// The application's defaults until the infrastructure registers the shard map: one database, nothing to route.
/// </summary>
internal sealed class Unsharded : IShardScope, IShardTopology
{
    public static readonly Unsharded Instance = new();

    public ValueTask RouteAsync(ShardKey key, CancellationToken cancellationToken) => ValueTask.CompletedTask;

    public bool ShareAPhysicalShard(Guid customerId, Guid otherCustomerId) => true;
}

/// <summary>Wallet's sharding switches the application reads (<c>Wallet:Sharding</c>; the map itself is the infrastructure's).</summary>
public sealed class ShardingOptions
{
    public const string SectionName = "Wallet:Sharding";

    /// <summary>
    /// Settle every transfer in two legs (debit on the sender's shard, credit on the recipient's, linked by
    /// <c>wallet.transfer-legs</c>) even when both wallets share a physical shard. Default false: such a transfer is
    /// posted in one transaction (the fast path). On in compose, so the storyline exercises the two legs on one database.
    /// </summary>
    public bool ForceTwoLegTransfers { get; set; }
}

/// <summary>The application's default directory: one database, so every wallet is in the unit of work.</summary>
public sealed class LocalWalletDirectory(Domain.Wallets.IWalletRepository wallets) : IWalletDirectory
{
    public async Task<RemoteWallet?> FindAsync(Guid walletId, CancellationToken cancellationToken) =>
        await wallets.GetAsync(walletId, cancellationToken).ConfigureAwait(false) is { } wallet ? new RemoteWallet(wallet, IsLocal: true) : null;
}
