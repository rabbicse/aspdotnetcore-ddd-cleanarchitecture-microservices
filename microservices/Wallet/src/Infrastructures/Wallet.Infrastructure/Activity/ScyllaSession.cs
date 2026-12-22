using Cassandra;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Wallet.Application.Abstractions.Activity;

namespace Wallet.Infrastructure.Activity;

/// <summary>
/// One driver session per process (ScyllaDB C# driver, the shard-aware fork of the DataStax driver), connected on first
/// use and again after a failed attempt, with the feed's statements prepared once.
/// </summary>
/// <remarks>
/// Policies: token-aware over DC-aware round robin (a request goes to a replica of its partition in the local DC, and
/// the shard-aware pool sends it to the connection of the shard that owns the token); the default retry policy wrapped
/// so that only idempotent statements are retried on a write timeout; constant speculative execution (idempotent
/// statements only, which all of the feed's are); exponential reconnection. Every statement is marked idempotent and
/// runs at <see cref="WalletActivityOptions.Consistency"/>.
/// </remarks>
public sealed partial class ScyllaSession(IOptions<WalletActivityOptions> options, ILogger<ScyllaSession> logger)
    : IAsyncDisposable, IDisposable
{
    private readonly WalletActivityOptions _options = options.Value;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Cluster? _cluster;
    private ScyllaStatements? _statements;

    /// <summary>The session and the prepared statements, connecting first if needed.</summary>
    /// <exception cref="WalletActivityStoreUnavailableException">No node could be reached, or the schema is missing.</exception>
    public async Task<ScyllaStatements> GetAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _statements) is { } ready)
        {
            return ready;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_statements is not null)
            {
                return _statements;
            }

            var cluster = BuildCluster();
            try
            {
                var session = await cluster.ConnectAsync(_options.Keyspace).ConfigureAwait(false);
                var statements = await ScyllaStatements.PrepareAsync(session, _options.Consistency).ConfigureAwait(false);
                _cluster = cluster;
                Volatile.Write(ref _statements, statements);
                var hosts = cluster.AllHosts().Count;
                LogConnected(logger, _options.Keyspace, hosts, _options.LocalDatacenter);
                return statements;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                await cluster.ShutdownAsync().ConfigureAwait(false);
                // No node, but also a keyspace or table that scylla-init has not created yet: the feed is unavailable
                // until it has, and the projection waits instead of dead-lettering.
                throw new WalletActivityStoreUnavailableException(
                    $"Could not open the ScyllaDB session on keyspace {_options.Keyspace}: {exception.GetType().Name}.", exception);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private Cluster BuildCluster()
    {
        var builder = Cluster.Builder()
            .AddContactPoints(_options.ContactPointsOrDefault())
            .WithPort(_options.Port)
            .WithLoadBalancingPolicy(new TokenAwarePolicy(new DCAwareRoundRobinPolicy(_options.LocalDatacenter)))
            .WithRetryPolicy(new IdempotenceAwareRetryPolicy(new DefaultRetryPolicy()))
            .WithReconnectionPolicy(new ExponentialReconnectionPolicy(500, 30_000))
            .WithSocketOptions(new SocketOptions()
                .SetConnectTimeoutMillis((int)_options.ConnectTimeout.TotalMilliseconds)
                .SetReadTimeoutMillis((int)_options.ReadTimeout.TotalMilliseconds))
            .WithQueryOptions(new QueryOptions()
                .SetConsistencyLevel(_options.Consistency)
                .SetDefaultIdempotence(true))
            .WithApplicationName("wallet")
            // Contact points by name are resolved again when the control connection reconnects (a node's container
            // may come back with another address).
            .WithUnresolvedContactPoints(true);

        if (_options.SpeculativeDelay > TimeSpan.Zero && _options.SpeculativeExecutions > 0)
        {
            builder = builder.WithSpeculativeExecutionPolicy(new ConstantSpeculativeExecutionPolicy(
                (long)_options.SpeculativeDelay.TotalMilliseconds, _options.SpeculativeExecutions));
        }

        if (!string.IsNullOrEmpty(_options.Username))
        {
            builder = builder.WithCredentials(_options.Username, _options.Password ?? string.Empty);
        }

        return builder.Build();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Connected to ScyllaDB keyspace {Keyspace} ({Hosts} node(s) known, local DC {Datacenter})")]
    private static partial void LogConnected(ILogger logger, string keyspace, int hosts, string datacenter);

    public async ValueTask DisposeAsync()
    {
        if (_cluster is not null)
        {
            await _cluster.ShutdownAsync().ConfigureAwait(false);
        }

        _gate.Dispose();
    }

    public void Dispose()
    {
        _cluster?.Shutdown();
        _gate.Dispose();
    }
}

/// <summary>The feed's prepared statements on a connected session.</summary>
public sealed class ScyllaStatements
{
    private ScyllaStatements(
        ISession session, PreparedStatement insertEntry, PreparedStatement insertMonth, PreparedStatement selectMonths,
        PreparedStatement selectPage)
    {
        Session = session;
        InsertEntry = insertEntry;
        InsertMonth = insertMonth;
        SelectMonths = selectMonths;
        SelectPage = selectPage;
    }

    public ISession Session { get; }

    public PreparedStatement InsertEntry { get; }

    public PreparedStatement InsertMonth { get; }

    public PreparedStatement SelectMonths { get; }

    public PreparedStatement SelectPage { get; }

    internal const string Columns =
        "wallet_id, month, occurred_at, event_id, kind, reference_id, counterparty_wallet_id, amount, balance_change, " +
        "currency, balance_after, reason_code";

    internal static async Task<ScyllaStatements> PrepareAsync(ISession session, ConsistencyLevel consistency)
    {
        async Task<PreparedStatement> Prepare(string cql)
        {
            var prepared = await session.PrepareAsync(cql).ConfigureAwait(false);
            // Upserts and reads only: safe to retry and to send speculatively.
            prepared.SetIdempotence(true);
            prepared.SetConsistencyLevel(consistency);
            return prepared;
        }

        return new ScyllaStatements(
            session,
            await Prepare($"INSERT INTO activity_by_wallet ({Columns}) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)").ConfigureAwait(false),
            await Prepare("INSERT INTO activity_months (wallet_id, month) VALUES (?, ?)").ConfigureAwait(false),
            await Prepare("SELECT month FROM activity_months WHERE wallet_id = ?").ConfigureAwait(false),
            await Prepare($"SELECT {Columns} FROM activity_by_wallet WHERE wallet_id = ? AND month = ?").ConfigureAwait(false));
    }
}
