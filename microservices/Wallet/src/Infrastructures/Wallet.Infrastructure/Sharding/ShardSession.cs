using System.Data;
using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using Wallet.Application.IntegrationEvents;
using Wallet.Application.Sharding;
using Wallet.Domain.Wallets;
using Wallet.Infrastructure.Persistence;

namespace Wallet.Infrastructure.Sharding;

/// <summary>
/// The physical shard of one DI scope (one request, one consumed message, one sweep step), and the two connections
/// its contexts use: the write <see cref="WalletDbContext"/> on <see cref="WriteConnection"/> (the shard's primary,
/// through PgBouncer) and the read-only one on <see cref="ReadConnection"/> (its standby, else the primary). The
/// contexts are created before anything routes the scope (the inbox filter and the handlers take them in their
/// constructors), so the connections exist first and get the shard's connection strings when the scope is routed.
/// </summary>
/// <remarks>
/// <para>A scope is routed once. Routing it to another shard after that, or after one of its connections was opened
/// (the inbox looked a message up on the default shard, say), throws <see cref="ShardRoutingException"/>: a unit of work
/// never spans two shards. A scope nothing routes works on <see cref="ShardMap.Legacy"/>.</para>
/// <para>S3: the scope keeps one snapshot of the shard map (<see cref="Map"/>), the newest when it is first routed. It
/// sees only the rows of the virtual shards its shard holds in that snapshot (<see cref="VisibleVShards"/>, a query
/// filter of the context: a move leaves the old copy behind until its cleanup), and its unit of work may change only
/// those, and none that is frozen (<see cref="EnsureWritable"/>).</para>
/// </remarks>
public sealed class ShardSession : IShardScope, IDisposable
{
    private readonly ShardMapSource _maps;
    private readonly ILegacyIdLocator _legacyIds;
    private bool _opened;

    /// <summary>A session on a fixed map (tests, tools).</summary>
    public ShardSession(ShardMap map) : this(new ShardMapSource(map), NoLegacyIdLocator.Instance)
    {
    }

    public ShardSession(ShardMapSource maps, ILegacyIdLocator legacyIds)
    {
        ArgumentNullException.ThrowIfNull(maps);
        ArgumentNullException.ThrowIfNull(legacyIds);
        _maps = maps;
        _legacyIds = legacyIds;
        Map = maps.Current;
        Current = Map.Legacy;
        WriteConnection = new NpgsqlConnection();
        ReadConnection = new NpgsqlConnection();
        Connect(Current);
        WriteConnection.StateChange += OnStateChange;
        ReadConnection.StateChange += OnStateChange;
    }

    /// <summary>The shard map this scope works by.</summary>
    public ShardMap Map { get; private set; }

    /// <summary>The shard this scope works on.</summary>
    public PhysicalShard Current { get; private set; }

    /// <summary>Whether something routed the scope (a request, a message key, a sweep).</summary>
    public bool IsRouted { get; private set; }

    /// <summary>The virtual shard the scope was routed by (a customer, or an id that carries or registered one).</summary>
    public VirtualShard? RoutedVirtualShard { get; private set; }

    /// <summary>The write context's connection: the shard's primary.</summary>
    public NpgsqlConnection WriteConnection { get; }

    /// <summary>The read-only context's connection: the shard's standby, else its primary.</summary>
    public NpgsqlConnection ReadConnection { get; }

    /// <summary>
    /// The virtual shards whose rows this scope sees: those <see cref="Current"/> holds in <see cref="Map"/>; null when
    /// it holds all 64 (no filter).
    /// </summary>
    public short[]? VisibleVShards => Map.OwnedBy(Current);

    /// <summary>Routes by a key that needs no lookup (a customer, a sharded id, nothing); an older id goes to the legacy shard.</summary>
    public void Route(ShardKey key) => Route(key, key.Shard);

    public async ValueTask RouteAsync(ShardKey key, CancellationToken cancellationToken)
    {
        var shard = key.Shard;
        if (shard is null && key.LegacyId is { } legacyId)
        {
            shard = await _legacyIds.FindAsync(legacyId, cancellationToken).ConfigureAwait(false);
        }

        Route(key, shard);
    }

    /// <summary>Puts the scope on <paramref name="shard"/> (a sweep or a relay that works shard by shard).</summary>
    /// <exception cref="ShardRoutingException">The scope already works on another shard.</exception>
    public void Enter(PhysicalShard shard)
    {
        ArgumentNullException.ThrowIfNull(shard);
        Refresh();
        if (shard.Name == Current.Name)
        {
            IsRouted = true;
            return;
        }

        if (IsRouted || _opened)
        {
            throw new ShardRoutingException(
                $"This unit of work is on shard '{Current.Name}'; it cannot also use shard '{shard.Name}'.");
        }

        Current = shard;
        Connect(shard);
        IsRouted = true;
    }

    /// <summary>
    /// Refuses a change of a virtual shard that is frozen in this scope's map (<see cref="ShardFrozenException"/>), or
    /// that the scope's shard does not hold (<see cref="ShardRoutingException"/>: a routing bug). Called by the write
    /// context before it saves.
    /// </summary>
    public void EnsureWritable(IEnumerable<short> changedVirtualShards)
    {
        ArgumentNullException.ThrowIfNull(changedVirtualShards);
        foreach (var value in changedVirtualShards.Distinct())
        {
            var virtualShard = VirtualShard.Restore(value);
            if (Map.IsFrozen(virtualShard))
            {
                throw new ShardFrozenException(
                    $"Virtual shard {virtualShard} is being moved to another database; retry in a moment.") { VirtualShard = value };
            }

            if (!ReferenceEquals(Map[virtualShard], Current))
            {
                throw new ShardRoutingException(
                    $"This unit of work is on shard '{Current.Name}', which does not hold virtual shard {virtualShard} (map version {Map.Version}).");
            }
        }
    }

    public void Dispose()
    {
        WriteConnection.StateChange -= OnStateChange;
        ReadConnection.StateChange -= OnStateChange;
        WriteConnection.Dispose();
        ReadConnection.Dispose();
    }

    private void Route(ShardKey key, VirtualShard? shard)
    {
        Refresh();
        if (shard is { } routed && RoutedVirtualShard is null)
        {
            RoutedVirtualShard = routed;
        }

        Enter(shard is { } virtualShard ? Map[virtualShard] : IsRouted ? Current : Map.Legacy);
    }

    // Before the scope is routed and has opened nothing, it takes the newest map (a consumer may have waited for a move).
    private void Refresh()
    {
        if (IsRouted || _opened)
        {
            return;
        }

        var latest = _maps.Current;
        if (ReferenceEquals(latest, Map))
        {
            return;
        }

        Map = latest;
        var current = Map.Find(Current.Name) ?? Map.Legacy;
        if (!ReferenceEquals(current, Current))
        {
            Current = current;
            Connect(current);
        }
    }

    private void Connect(PhysicalShard shard)
    {
        WriteConnection.ConnectionString = shard.ConnectionString ?? string.Empty;
        ReadConnection.ConnectionString = shard.QueryConnectionString ?? string.Empty;
    }

    private void OnStateChange(object sender, StateChangeEventArgs change)
    {
        if (change.CurrentState == ConnectionState.Open)
        {
            _opened = true;
        }
    }
}

/// <summary>The application's topology port on the scope's map: two customers on one physical shard, neither frozen.</summary>
internal sealed class SessionTopology(ShardSession session) : IShardTopology
{
    public bool ShareAPhysicalShard(Guid customerId, Guid otherCustomerId) => session.Map.ShareAPhysicalShard(customerId, otherCustomerId);
}

/// <summary>Scopes put on one physical shard, for the services that work shard by shard (sweeps, monitors, relays).</summary>
public static class ShardScopes
{
    /// <summary>The physical shards (the map is a singleton; a throwaway scope reaches it from a scope factory).</summary>
    public static IReadOnlyList<PhysicalShard> Shards(this IServiceScopeFactory scopes)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        using var scope = scopes.CreateScope();
        return scope.ServiceProvider.GetRequiredService<ShardMapSource>().Configured.Shards;
    }

    /// <summary>A new scope on <paramref name="shard"/>.</summary>
    public static AsyncServiceScope CreateShardScope(this IServiceScopeFactory scopes, PhysicalShard shard)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ShardSession>().Enter(shard);
        return scope;
    }
}

/// <summary>A scope factory whose scopes are all on one physical shard: hands each relay its shard's outbox.</summary>
internal sealed class ShardScopeFactory(IServiceScopeFactory inner, PhysicalShard shard) : IServiceScopeFactory
{
    public IServiceScope CreateScope()
    {
        var scope = inner.CreateScope();
        scope.ServiceProvider.GetRequiredService<ShardSession>().Enter(shard);
        return scope;
    }
}

/// <summary>
/// Wallet.Worker's routing of a consumed message, outermost (before the inbox, which looks the event up and writes its
/// row in the shard's transaction): the scope goes to the shard of the message key (<see cref="WalletTopics.ShardKeyOf"/>).
/// A message of a virtual shard that is frozen for a move waits here (the offset is not committed) until the move has
/// switched it over, then goes to its new shard; past <c>Wallet:Sharding:Catalog:FrozenWait</c> it fails and the
/// consumer retries it.
/// </summary>
internal sealed class ShardRoutingFilter(
    ShardSession session, ShardMapSource maps, ILegacyIdLocator legacyIds, IOptions<ShardCatalogOptions> options, TimeProvider clock) : IConsumeFilter
{
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(200);

    public async Task InvokeAsync(ConsumeContext context, ConsumeDelegate next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var key = WalletTopics.ShardKeyOf(context.Message.Topic, context.Message.Key);
        var shard = key.Shard ?? (key.LegacyId is { } legacyId ? await legacyIds.FindAsync(legacyId, cancellationToken).ConfigureAwait(false) : null);
        if (shard is { } frozen && maps.Current.IsFrozen(frozen))
        {
            var deadline = clock.GetUtcNow() + options.Value.FrozenWait;
            while (maps.Current.IsFrozen(frozen))
            {
                if (clock.GetUtcNow() >= deadline)
                {
                    throw new ShardFrozenException($"Virtual shard {frozen} is still being moved; the message is retried.") { VirtualShard = frozen.Value };
                }

                await Task.Delay(Poll, clock, cancellationToken).ConfigureAwait(false);
            }
        }

        await session.RouteAsync(key, cancellationToken).ConfigureAwait(false);
        await next(context, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>One outbox relay per physical shard (the library's relay, on a scope factory pinned to the shard).</summary>
internal static class ShardOutboxRelays
{
    public static OutboxRelay<WalletDbContext> Create(IServiceProvider services, PhysicalShard shard) =>
        new(
            new ShardScopeFactory(services.GetRequiredService<IServiceScopeFactory>(), shard),
            services.GetRequiredService<IEventProducer>(),
            services.GetRequiredService<IOptions<OutboxOptions>>(),
            services.GetRequiredService<OutboxMetrics>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILogger<OutboxRelay<WalletDbContext>>>());
}

/// <summary>
/// A transfer's recipient, wherever it lives: on the scope's shard it is loaded into the unit of work; on another it
/// is read in a scope of its own on that shard (a point read by the shard inside the wallet id, or where an id from
/// before sharding was moved to) and only looked at. A recipient whose virtual shard is frozen for a move is also only
/// looked at, so the sender's request does not touch a frozen row.
/// </summary>
internal sealed class ShardedWalletDirectory(
    ShardSession session, ILegacyIdLocator legacyIds, IWalletRepository wallets, IServiceScopeFactory scopes) : IWalletDirectory
{
    public async Task<RemoteWallet?> FindAsync(Guid walletId, CancellationToken cancellationToken)
    {
        var key = ShardKey.ForId(walletId);
        var virtualShard = key.Shard ?? (key.LegacyId is { } legacyId ? await legacyIds.FindAsync(legacyId, cancellationToken).ConfigureAwait(false) : null);
        var map = session.Map;
        var shard = virtualShard is { } known ? map[known] : session.Current;
        if (shard.Name == session.Current.Name && !(virtualShard is { } frozen && map.IsFrozen(frozen)))
        {
            return await wallets.GetAsync(walletId, cancellationToken).ConfigureAwait(false) is { } local
                ? new RemoteWallet(local, IsLocal: true)
                : null;
        }

        await using var scope = scopes.CreateShardScope(shard);
        return await scope.ServiceProvider.GetRequiredService<IWalletRepository>().GetAsync(walletId, cancellationToken).ConfigureAwait(false) is { } remote
            ? new RemoteWallet(remote, IsLocal: false)
            : null;
    }
}
