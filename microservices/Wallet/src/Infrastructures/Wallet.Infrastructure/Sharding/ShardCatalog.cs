using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;
using Wallet.Application.Sharding;

namespace Wallet.Infrastructure.Sharding;

/// <summary>
/// The current shard map of this process (singleton). It starts as the configured map; with the catalog
/// (<see cref="ShardCatalog"/>) it follows the newest map <c>wallet-reshard</c> published there. Each scope takes the
/// snapshot that is current when it is routed (<see cref="ShardSession"/>), so a unit of work never sees two maps.
/// </summary>
public sealed class ShardMapSource
{
    private ShardMap _current;

    public ShardMapSource(ShardMap configured)
    {
        ArgumentNullException.ThrowIfNull(configured);
        Configured = configured;
        _current = configured;
    }

    /// <summary>The map of the configuration: the physical shards, their connections, and the catalog's first map.</summary>
    public ShardMap Configured { get; }

    /// <summary>The map in force now.</summary>
    public ShardMap Current => Volatile.Read(ref _current);

    /// <summary>Whether the map came from the catalog at least once (else the configured map is in force).</summary>
    public bool FromCatalog { get; private set; }

    /// <summary>Puts the catalog's map <paramref name="version"/> in force if it is newer than the current one.</summary>
    /// <returns>The map in force afterwards, and whether it changed.</returns>
    /// <exception cref="InvalidOperationException">The document is not a valid map of the configured shards.</exception>
    public (ShardMap Map, bool Changed) Apply(int version, ShardMapDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var current = Current;
        if (FromCatalog && version <= current.Version)
        {
            return (current, false);
        }

        var next = Configured.With(version, document);
        Volatile.Write(ref _current, next);
        FromCatalog = true;
        return (next, true);
    }
}

/// <summary>
/// The catalog (docs/design/11-postgres-sharding-plan.md, section 6): tables in the legacy shard's database that hold
/// the shard map's versions (<c>shard_maps</c>), the version each Wallet process uses (<c>shard_map_acks</c>, so a move
/// knows when every replica follows a change), where ids from before sharding live (<c>legacy_ids</c>), and the moves
/// (<c>reshard_moves</c>). Plain statements through PgBouncer in transaction mode: no session state.
/// </summary>
public sealed class ShardCatalog(ShardMapSource maps)
{
    /// <summary>PostgreSQL's <c>undefined_table</c>: the catalog's migration has not run yet.</summary>
    public const string UndefinedTable = "42P01";

    /// <summary>The database the catalog lives in: the legacy shard's primary.</summary>
    public string ConnectionString => maps.Configured.Legacy.ConnectionString
        ?? throw new InvalidOperationException("The legacy shard has no connection string, so there is no shard map catalog.");

    public async Task<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new NpgsqlConnection(ConnectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>The newest map in the catalog; null when it has none yet.</summary>
    public async Task<(int Version, ShardMapDocument Document)?> ReadLatestAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            "SELECT version, document::text FROM shard_maps ORDER BY version DESC LIMIT 1", connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? (reader.GetInt32(0), ShardMapDocument.FromJson(reader.GetString(1)))
            : null;
    }

    /// <summary>
    /// Stores <paramref name="document"/> as version <paramref name="version"/>, only if the newest stored version is
    /// still <paramref name="expectedVersion"/> (null: the catalog is empty). False when someone else was first.
    /// </summary>
    public async Task<bool> PublishAsync(int? expectedVersion, int version, ShardMapDocument document, string note, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO shard_maps (version, document, note)
            SELECT @version, @document::jsonb, @note
            WHERE coalesce((SELECT max(version) FROM shard_maps), -1) = coalesce(@expected, -1)
            ON CONFLICT (version) DO NOTHING
            """, connection);
        command.Parameters.AddWithValue("version", version);
        command.Parameters.AddWithValue("document", document.ToJson());
        command.Parameters.AddWithValue("note", note);
        command.Parameters.Add(new NpgsqlParameter("expected", NpgsqlDbType.Integer) { Value = (object?)expectedVersion ?? DBNull.Value });
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <summary>Records that <paramref name="instance"/> uses map <paramref name="version"/> (now, by the database's clock).</summary>
    public async Task AcknowledgeAsync(string instance, string service, int version, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO shard_map_acks (instance, service, version, seen_on) VALUES (@instance, @service, @version, now())
            ON CONFLICT (instance) DO UPDATE SET version = excluded.version, seen_on = excluded.seen_on, service = excluded.service
            """, connection);
        command.Parameters.AddWithValue("instance", instance);
        command.Parameters.AddWithValue("service", service);
        command.Parameters.AddWithValue("version", version);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The processes seen within <paramref name="window"/> and the map version each uses.</summary>
    public async Task<IReadOnlyList<MapAcknowledgement>> LiveAcknowledgementsAsync(TimeSpan window, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            """
            SELECT instance, service, version, seen_on FROM shard_map_acks
            WHERE seen_on > now() - make_interval(secs => @window) ORDER BY service, instance
            """, connection);
        command.Parameters.AddWithValue("window", window.TotalSeconds);
        var acknowledgements = new List<MapAcknowledgement>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            acknowledgements.Add(new MapAcknowledgement(reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetDateTime(3)));
        }

        return acknowledgements;
    }

    /// <summary>The virtual shard of an id from before sharding, once a move registered it; null when not registered.</summary>
    public async Task<VirtualShard?> FindLegacyIdAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand("SELECT vshard FROM legacy_ids WHERE id = @id", connection);
        command.Parameters.AddWithValue("id", id);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is short value
            ? VirtualShard.Restore(value)
            : null;
    }

    /// <summary>Whether <paramref name="exception"/> says the catalog's tables do not exist (not migrated yet).</summary>
    public static bool IsMissing(Exception exception) => exception is DbException { SqlState: UndefinedTable };
}

/// <summary>A Wallet process and the shard map version it uses (<c>shard_map_acks</c>).</summary>
public sealed record MapAcknowledgement(string Instance, string Service, int Version, DateTime SeenOn);

/// <summary>
/// Where an id from before sharding (a UUIDv7, no shard inside) lives (port of <see cref="ShardSession"/>): such ids
/// were all on the legacy shard, until a move took their virtual shard elsewhere; the move registers them in
/// <c>legacy_ids</c> first (id → virtual shard, which never changes for an id).
/// </summary>
public interface ILegacyIdLocator
{
    /// <summary>The id's virtual shard; null when it was never moved (it is on the legacy shard).</summary>
    ValueTask<VirtualShard?> FindAsync(Guid id, CancellationToken cancellationToken);
}

/// <summary>No catalog: every id from before sharding is on the legacy shard (S0-S2's rule).</summary>
internal sealed class NoLegacyIdLocator : ILegacyIdLocator
{
    public static readonly NoLegacyIdLocator Instance = new();

    public ValueTask<VirtualShard?> FindAsync(Guid id, CancellationToken cancellationToken) => ValueTask.FromResult<VirtualShard?>(null);
}

/// <summary>
/// <see cref="ILegacyIdLocator"/> on the catalog, with the answers it found kept in memory for good (an id's virtual
/// shard never changes; only the map does). An id not found is asked again next time (a move may register it later).
/// </summary>
internal sealed class CatalogLegacyIdLocator(ShardCatalog catalog) : ILegacyIdLocator
{
    private const int MaxCached = 100_000;
    private readonly ConcurrentDictionary<Guid, VirtualShard> _found = new();

    public async ValueTask<VirtualShard?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        if (_found.TryGetValue(id, out var cached))
        {
            return cached;
        }

        try
        {
            if (await catalog.FindLegacyIdAsync(id, cancellationToken).ConfigureAwait(false) is not { } shard)
            {
                return null;
            }

            if (_found.Count < MaxCached)
            {
                _found[id] = shard;
            }

            return shard;
        }
        catch (Exception exception) when (ShardCatalog.IsMissing(exception))
        {
            return null; // not migrated yet: nothing was ever moved
        }
    }
}

/// <summary>
/// Follows the catalog's shard map (hosted in Wallet.API and Wallet.Worker): every <c>PollInterval</c> it reads the
/// newest map, puts it in force when it is newer, and records the version this process uses in <c>shard_map_acks</c>,
/// which is how <c>wallet-reshard</c> knows every replica has stopped writing a frozen virtual shard, or follows a flip.
/// A catalog that cannot be read keeps the map in force (a warning, then retries).
/// </summary>
public sealed partial class ShardMapWatcher(
    ShardMapSource maps,
    ShardCatalog catalog,
    IOptions<ShardCatalogOptions> options,
    ILogger<ShardMapWatcher> logger) : BackgroundService
{
    private static readonly string Service = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name ?? "Wallet";

    /// <summary>This process in <c>shard_map_acks</c>: host, process id and a random part.</summary>
    public string Instance { get; } = $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid().ToString("N")[..8]}";

    /// <summary>
    /// Reads the catalog's map once before the process serves anything, so a replica that starts after a move never
    /// routes by the configured map. Retries for up to <paramref name="patience"/>; an empty or missing catalog keeps
    /// the configured map.
    /// </summary>
    /// <exception cref="InvalidOperationException">The catalog could not be read in time.</exception>
    public async Task LoadAsync(TimeSpan patience, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + patience;
        while (true)
        {
            try
            {
                await RefreshAsync(cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (Exception exception) when (ShardCatalog.IsMissing(exception))
            {
                LogNoCatalog(logger, maps.Current.Version);
                return;
            }
            catch (Exception exception) when (exception is DbException or TimeoutException && DateTime.UtcNow < deadline)
            {
                LogCatalogUnreadable(logger, exception);
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is DbException or TimeoutException)
            {
                throw new InvalidOperationException("The shard map catalog could not be read; refusing to route by a map that may be stale.", exception);
            }
        }
    }

    /// <summary>One poll: the newest map, put in force if newer, then this process's acknowledgement.</summary>
    public async Task<ShardMap> RefreshAsync(CancellationToken cancellationToken)
    {
        if (await catalog.ReadLatestAsync(cancellationToken).ConfigureAwait(false) is { } latest)
        {
            var (map, changed) = maps.Apply(latest.Version, latest.Document);
            if (changed && logger.IsEnabled(LogLevel.Information))
            {
                LogApplied(logger, map.Version, string.Join("; ", map.Shards.Select(shard => $"{shard.Name}={map.RangesOf(shard)}")),
                    latest.Document.Frozen);
            }
        }

        await catalog.AcknowledgeAsync(Instance, Service, maps.Current.Version, cancellationToken).ConfigureAwait(false);
        return maps.Current;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var failing = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RefreshAsync(stoppingToken).ConfigureAwait(false);
                failing = false;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                if (!failing)
                {
                    LogCatalogUnreadable(logger, exception);
                }

                failing = true;
            }

            try
            {
                await Task.Delay(options.Value.PollInterval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Shard map version {Version} in force: {Shards}; frozen: [{Frozen}]")]
    private static partial void LogApplied(ILogger logger, int version, string shards, string frozen);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The shard map catalog cannot be read; the map in force stays")]
    private static partial void LogCatalogUnreadable(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No shard map catalog yet (not migrated): the configured map, version {Version}, is in force")]
    private static partial void LogNoCatalog(ILogger logger, int version);
}

/// <summary>The catalog's tables (SQL, created by migration <c>Resharding</c>).</summary>
[SuppressMessage("Design", "CA1034", Justification = "Constants only.")]
internal static class ShardCatalogSchema
{
    public const string Tables = """
        CREATE TABLE IF NOT EXISTS shard_maps (
            version integer PRIMARY KEY,
            document jsonb NOT NULL,
            note text NOT NULL DEFAULT '',
            created_on timestamptz NOT NULL DEFAULT now());
        CREATE TABLE IF NOT EXISTS shard_map_acks (
            instance text PRIMARY KEY,
            service text NOT NULL,
            version integer NOT NULL,
            seen_on timestamptz NOT NULL);
        CREATE TABLE IF NOT EXISTS legacy_ids (
            id uuid PRIMARY KEY,
            vshard smallint NOT NULL);
        CREATE TABLE IF NOT EXISTS reshard_moves (
            id uuid PRIMARY KEY,
            vshards text NOT NULL,
            source text NOT NULL,
            target text NOT NULL,
            state text NOT NULL,
            fenced_on timestamptz NULL,
            started_on timestamptz NOT NULL DEFAULT now(),
            updated_on timestamptz NOT NULL DEFAULT now(),
            finished_on timestamptz NULL,
            lease_owner text NULL,
            lease_until timestamptz NULL,
            last_error text NULL,
            report text NULL);
        CREATE UNIQUE INDEX IF NOT EXISTS ux_reshard_moves_one_active ON reshard_moves ((true))
            WHERE state NOT IN ('done', 'rolled_back');
        CREATE TABLE IF NOT EXISTS reshard_marks (
            move_id uuid NOT NULL,
            mark integer NOT NULL,
            created_on timestamptz NOT NULL DEFAULT now(),
            PRIMARY KEY (move_id, mark));
        CREATE TABLE IF NOT EXISTS reshard_fences (
            vshard smallint PRIMARY KEY,
            move_id uuid NOT NULL,
            kind text NOT NULL,
            created_on timestamptz NOT NULL DEFAULT now());
        """;

    /// <summary>
    /// The fence: a row trigger on every table with a <c>vshard</c> column refuses a change of a virtual shard listed in
    /// <c>reshard_fences</c> (frozen for a move, or moved away from this database), unless the transaction is
    /// <c>wallet-reshard</c>'s own (<c>SET LOCAL wallet.reshard = 'on'</c>). SQLSTATE <c>WR503</c>, which Wallet turns into
    /// a <c>503</c>. Logical replication's apply does not fire it (replica role), so a move's copy is never fenced.
    /// </summary>
    public const string FenceFunction = """
        CREATE OR REPLACE FUNCTION wallet_reshard_fence() RETURNS trigger LANGUAGE plpgsql AS $fn$
        DECLARE
          v smallint;
        BEGIN
          IF TG_OP = 'DELETE' THEN v := OLD.vshard; ELSE v := NEW.vshard; END IF;
          IF v IS NOT NULL
             AND EXISTS (SELECT 1 FROM reshard_fences f WHERE f.vshard = v)
             AND coalesce(current_setting('wallet.reshard', true), '') <> 'on' THEN
            RAISE EXCEPTION 'virtual shard % is fenced on this database: it is being moved or was moved away', v
              USING ERRCODE = 'WR503';
          END IF;
          IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
          RETURN NEW;
        END
        $fn$;
        """;

    /// <summary>The SQLSTATE of the fence.</summary>
    public const string FencedSqlState = "WR503";

    public static string FenceTrigger(string table) =>
        $"""
        DROP TRIGGER IF EXISTS wallet_reshard_fence ON {table};
        CREATE TRIGGER wallet_reshard_fence BEFORE INSERT OR UPDATE OR DELETE ON {table}
            FOR EACH ROW EXECUTE FUNCTION wallet_reshard_fence();
        """;
}
