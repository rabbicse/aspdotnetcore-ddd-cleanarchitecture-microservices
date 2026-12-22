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
/// A scope is routed once. Routing it to another shard after that, or after one of its connections was opened (the
/// inbox looked a message up on the default shard, say), throws <see cref="ShardRoutingException"/>: a unit of work
/// never spans two shards. A scope nothing routes works on <see cref="ShardMap.Legacy"/>.
/// </remarks>
public sealed class ShardSession : IShardScope, IDisposable
{
    private readonly ShardMap _map;
    private bool _opened;

    public ShardSession(ShardMap map)
    {
        ArgumentNullException.ThrowIfNull(map);
        _map = map;
        Current = map.Legacy;
        WriteConnection = new NpgsqlConnection();
        ReadConnection = new NpgsqlConnection();
        Connect(Current);
        WriteConnection.StateChange += OnStateChange;
        ReadConnection.StateChange += OnStateChange;
    }

    /// <summary>The shard this scope works on.</summary>
    public PhysicalShard Current { get; private set; }

    /// <summary>Whether something routed the scope (a request, a message key, a sweep).</summary>
    public bool IsRouted { get; private set; }

    /// <summary>The write context's connection: the shard's primary.</summary>
    public NpgsqlConnection WriteConnection { get; }

    /// <summary>The read-only context's connection: the shard's standby, else its primary.</summary>
    public NpgsqlConnection ReadConnection { get; }

    public void Route(ShardKey key) =>
        Enter(key.Shard is { } shard ? _map[shard] : IsRouted ? Current : _map.Legacy);

    /// <summary>Puts the scope on <paramref name="shard"/> (a sweep or a relay that works shard by shard).</summary>
    /// <exception cref="ShardRoutingException">The scope already works on another shard.</exception>
    public void Enter(PhysicalShard shard)
    {
        ArgumentNullException.ThrowIfNull(shard);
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

    public void Dispose()
    {
        WriteConnection.StateChange -= OnStateChange;
        ReadConnection.StateChange -= OnStateChange;
        WriteConnection.Dispose();
        ReadConnection.Dispose();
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

/// <summary>Scopes put on one physical shard, for the services that work shard by shard (sweeps, monitors, relays).</summary>
public static class ShardScopes
{
    /// <summary>The physical shards (the map is a singleton; a throwaway scope reaches it from a scope factory).</summary>
    public static IReadOnlyList<PhysicalShard> Shards(this IServiceScopeFactory scopes)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        using var scope = scopes.CreateScope();
        return scope.ServiceProvider.GetRequiredService<ShardMap>().Shards;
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
/// </summary>
internal sealed class ShardRoutingFilter(ShardSession session) : IConsumeFilter
{
    public Task InvokeAsync(ConsumeContext context, ConsumeDelegate next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        session.Route(WalletTopics.ShardKeyOf(context.Message.Topic, context.Message.Key));
        return next(context, cancellationToken);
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
/// is read in a scope of its own on that shard (a point read by the shard inside the wallet id) and only looked at.
/// A wallet id from before sharding is on the scope's shard (all of them are on the legacy shard until S3 moves one).
/// </summary>
internal sealed class ShardedWalletDirectory(
    ShardSession session, ShardMap map, IWalletRepository wallets, IServiceScopeFactory scopes) : IWalletDirectory
{
    public async Task<RemoteWallet?> FindAsync(Guid walletId, CancellationToken cancellationToken)
    {
        var shard = ShardKey.ForId(walletId).Shard is { } virtualShard ? map[virtualShard] : session.Current;
        if (shard.Name == session.Current.Name)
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
