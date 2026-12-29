using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using Npgsql;
using Wallet.Application.Sharding;
using static Wallet.Infrastructure.Sharding.Resharding.ReshardSql;

namespace Wallet.Infrastructure.Sharding.Resharding;

/// <summary>
/// <c>wallet-reshard</c> (docs/design/11-postgres-sharding-plan.md, section 6): moves virtual shards from one physical
/// shard to another under load, with core PostgreSQL only. Each step checks what is already done and does the rest,
/// so a run that stopped or crashed is resumed by running it again; until the flip it can be rolled back.
/// </summary>
/// <remarks>
/// <para>The steps: <b>copy</b> (register the moving ids from before sharding, re-clear fast-path transfers that would
/// straddle the two shards, a publication with a <c>vshard IN (...)</c> row filter on the source, a subscription on
/// the target, initial sync); <b>freeze</b> (a map version with the virtual shards frozen, every live replica
/// following it, then the fence on the source: the tables locked for a moment so in-flight writers finish, and a fence
/// row that the trigger checks; re-clear again, drain the source outbox, wait for a marker row to reach the target);
/// <b>verify</b> (counts and row checksums per table and virtual shard, ledger and clearing sums, wallet balances);
/// <b>flip</b> (drop the subscription and the slot, fence the source for good and unfence the target, a map version
/// pointing at the target but still frozen, then one unfrozen; every live replica following each); <b>cleanup</b>
/// (delete the source's old copy in batches, replica identity back, vacuum).</para>
/// <para>A failure between the freeze and the flip unfreezes (the move goes back to <see cref="MoveState.Copied"/>),
/// so the moving virtual shards never stay frozen because of an error; only a crash leaves them frozen until a resume
/// or a rollback.</para>
/// </remarks>
[SuppressMessage("Security", "CA2100", Justification = "Identifiers come from the EF model and the tool's own names, never from input.")]
public sealed class ReshardRunner(ShardMapSource maps, ShardCatalog catalog, ReshardTables tables, TextWriter output, TimeProvider clock)
{
    /// <summary>How long a replica counts as live after its last acknowledgement.</summary>
    private static readonly TimeSpan LiveWindow = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan LeaseLength = TimeSpan.FromSeconds(60);

    private readonly string _runner = $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid().ToString("N")[..8]}";

    public async Task<int> RunAsync(ReshardRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            return request.Verb switch
            {
                "status" => await StatusAsync(cancellationToken).ConfigureAwait(false),
                "rollback" => await RollbackAsync(cancellationToken).ConfigureAwait(false),
                "plan" => await PlanAsync(request, cancellationToken).ConfigureAwait(false),
                _ when request.DryRun => await PlanAsync(request, cancellationToken).ConfigureAwait(false),
                _ => await MoveAsync(request, cancellationToken).ConfigureAwait(false),
            };
        }
        catch (ReshardException refused)
        {
            Say($"REFUSED: {refused.Message}");
            return 1;
        }
    }

    // ---- plan -------------------------------------------------------------------------------------------------------

    private async Task<int> PlanAsync(ReshardRequest request, CancellationToken cancellationToken)
    {
        var (version, document) = await LatestAsync(cancellationToken).ConfigureAwait(false);
        var map = maps.Configured.With(version, document);
        var active = await ActiveMoveAsync(cancellationToken).ConfigureAwait(false);
        var (shards, source, target) = active is not null && request.VirtualShards is null
            ? (active.VirtualShards, Shard(active.Source), Shard(active.Target))
            : Resolve(request, map);
        Say($"plan: move virtual shards {ShardMap.Ranges(shards)} from '{source.Name}' to '{target.Name}' (map version {version}; nothing is changed)");
        if (active is not null)
        {
            Say($"  active move {active.Id:N}: {ShardMap.Ranges(active.VirtualShards)} {active.Source} -> {active.Target}, state {ReshardCommandLine.Name(active.State)}");
        }

        await PreflightAsync(map, shards, source, target, resuming: active is not null, cancellationToken).ConfigureAwait(false);
        foreach (var table in tables.Names)
        {
            var onSource = await CountAsync(source, table, shards, cancellationToken).ConfigureAwait(false);
            var onTarget = await CountAsync(target, table, shards, cancellationToken).ConfigureAwait(false);
            Say($"  {table,-20} rows to move {onSource,8}   already on the target {onTarget,6}");
        }

        Say($"  fast-path transfers to re-clear (their two wallets end up apart): {await CrossingAsync(source, shards, cancellationToken).ConfigureAwait(false)}");
        if (source.Name == maps.Configured.Legacy.Name)
        {
            Say($"  ids from before sharding to register: {await LegacyCountAsync(source, shards, cancellationToken).ConfigureAwait(false)}");
        }

        Say($"  source outbox not yet published: {await OutboxBacklogAsync(source, null, cancellationToken).ConfigureAwait(false)}");
        await SayReplicasAsync(cancellationToken).ConfigureAwait(false);
        Say("plan: ok");
        return 0;
    }

    // ---- move ---------------------------------------------------------------------------------------------------------

    private async Task<int> MoveAsync(ReshardRequest request, CancellationToken cancellationToken)
    {
        var (version, document) = await LatestAsync(cancellationToken).ConfigureAwait(false);
        var map = maps.Configured.With(version, document);
        var move = await ActiveMoveAsync(cancellationToken).ConfigureAwait(false);
        if (move is null)
        {
            if (request.Verb != "move" && request.Verb != "copy")
            {
                throw new ReshardException($"No move is active; start one with 'move' (or 'copy') and --vshards, --to.");
            }

            var (shards, source, target) = Resolve(request, map);
            await PreflightAsync(map, shards, source, target, resuming: false, cancellationToken).ConfigureAwait(false);
            move = await CreateMoveAsync(shards, source, target, cancellationToken).ConfigureAwait(false);
            Say($"move {move.Id:N}: virtual shards {ShardMap.Ranges(shards)} from '{source.Name}' to '{target.Name}' (map version {version})");
        }
        else
        {
            if ((request.VirtualShards is { } asked && !asked.SequenceEqual(move.VirtualShards))
                || (request.To is { } to && to != move.Target)
                || (request.From is { } from && from != move.Source))
            {
                throw new ReshardException(
                    $"Move {move.Id:N} ({ShardMap.Ranges(move.VirtualShards)} {move.Source} -> {move.Target}) is active: finish it ('move') or undo it ('rollback') first.");
            }

            Say($"move {move.Id:N}: resuming at state '{ReshardCommandLine.Name(move.State)}' ({ShardMap.Ranges(move.VirtualShards)} {move.Source} -> {move.Target})");
        }

        await TakeLeaseAsync(move, cancellationToken).ConfigureAwait(false);
        try
        {
            var stopAt = request.StopAt;
            var timeouts = request.Timeouts;
            while (move.State < stopAt && move.State != MoveState.Done)
            {
                await RenewLeaseAsync(move, cancellationToken).ConfigureAwait(false);
                move = move.State switch
                {
                    MoveState.Copying => await CopyAsync(move, timeouts, cancellationToken).ConfigureAwait(false),
                    MoveState.Copied or MoveState.Frozen or MoveState.Fenced => await FreezeStepAsync(move, timeouts, stopAt, cancellationToken).ConfigureAwait(false),
                    MoveState.Synced => await GuardedAsync(move, () => VerifyAsync(move, cancellationToken), cancellationToken).ConfigureAwait(false),
                    MoveState.Verified => await SwitchAsync(move, timeouts, cancellationToken).ConfigureAwait(false),
                    MoveState.Switched => await GoLiveAsync(move, timeouts, cancellationToken).ConfigureAwait(false),
                    MoveState.Live => await CleanupAsync(move, cancellationToken).ConfigureAwait(false),
                    _ => throw new ReshardException($"Move {move.Id:N} is {ReshardCommandLine.Name(move.State)}."),
                };
            }

            Say($"move {move.Id:N}: {ReshardCommandLine.Name(move.State)}");
            return 0;
        }
        catch (ReshardStepFailedException failed)
        {
            Say($"FAILED: {failed.Message}");
            return 1;
        }
        finally
        {
            await ReleaseLeaseAsync(move, CancellationToken.None).ConfigureAwait(false);
        }
    }

    // copying -> copied
    private async Task<Move> CopyAsync(Move move, ReshardTimeouts timeouts, CancellationToken cancellationToken)
    {
        var source = Shard(move.Source);
        var target = Shard(move.Target);
        var shards = move.VirtualShards;
        var name = move.ObjectName;

        if (source.Name == maps.Configured.Legacy.Name)
        {
            var registered = await RegisterLegacyIdsAsync(source, shards, cancellationToken).ConfigureAwait(false);
            Say($"copy: {registered} ids from before sharding registered in legacy_ids");
        }

        var recleared = await ReclearAsync(source, shards, cancellationToken).ConfigureAwait(false);
        Say($"copy: {recleared} fast-path transfers re-cleared (their wallets end up on two shards)");

        foreach (var table in tables.Names)
        {
            await WithLockRetryAsync(() => ExecuteAsync(source.ConnectionString!,
                $"SET LOCAL lock_timeout = '2s'; ALTER TABLE {table} REPLICA IDENTITY FULL", cancellationToken, transaction: true), cancellationToken).ConfigureAwait(false);
        }

        if (await ScalarAsync<long>(source.ConnectionString!, "SELECT count(*) FROM pg_publication WHERE pubname = @n", cancellationToken,
                p => p.AddWithValue("n", name)).ConfigureAwait(false) == 0)
        {
            var filter = Literal(shards);
            var list = string.Join(", ", tables.Names.Select(table => $"{table} WHERE (vshard IN ({filter}))"))
                       + $", reshard_marks WHERE (move_id = {Quote(move.Id.ToString())}::uuid)";
            await ExecuteAsync(source.ConnectionString!,
                $"CREATE PUBLICATION {name} FOR TABLE {list} WITH (publish = 'insert, update, delete')", cancellationToken).ConfigureAwait(false);
            Say($"copy: publication {name} on '{source.Name}' (row filter vshard IN ({ShardMap.Ranges(shards)}))");
        }

        if (await ScalarAsync<long>(source.ConnectionString!, "SELECT count(*) FROM pg_replication_slots WHERE slot_name = @n", cancellationToken,
                p => p.AddWithValue("n", name)).ConfigureAwait(false) == 0)
        {
            await ExecuteAsync(source.ConnectionString!, "SELECT pg_create_logical_replication_slot(@n, 'pgoutput')", cancellationToken,
                p => p.AddWithValue("n", name)).ConfigureAwait(false);
            Say($"copy: logical replication slot {name} on '{source.Name}'");
        }

        if (await SubscriptionExistsAsync(target, name, cancellationToken).ConfigureAwait(false) is false)
        {
            var conninfo = Conninfo(source.ReplicationConnectionString!);
            await ExecuteAsync(target.ConnectionString!,
                $"CREATE SUBSCRIPTION {name} CONNECTION {Quote(conninfo)} PUBLICATION {name} " +
                $"WITH (create_slot = false, slot_name = {Quote(name)}, copy_data = true, binary = true)", cancellationToken).ConfigureAwait(false);
            Say($"copy: subscription {name} on '{target.Name}'");
        }

        var started = clock.GetUtcNow();
        while (true)
        {
            await RenewLeaseAsync(move, cancellationToken).ConfigureAwait(false);
            var states = await QueryAsync(target.ConnectionString!,
                "SELECT r.srsubstate::text, count(*) FROM pg_subscription_rel r JOIN pg_subscription s ON s.oid = r.srsubid WHERE s.subname = @n GROUP BY 1",
                reader => (State: reader.GetString(0), Count: reader.GetInt64(1)), cancellationToken, p => p.AddWithValue("n", name)).ConfigureAwait(false);
            var total = states.Sum(state => state.Count);
            var ready = states.Where(state => state.State is "r").Sum(state => state.Count);
            if (total == tables.Names.Count + 1 && ready == total)
            {
                break;
            }

            if (clock.GetUtcNow() - started > timeouts.Copy)
            {
                throw new ReshardStepFailedException($"The initial copy is not ready after {timeouts.Copy} ({ready} of {total} tables).");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500), clock, cancellationToken).ConfigureAwait(false);
        }

        Say($"copy: initial copy done in {(clock.GetUtcNow() - started).TotalSeconds:F1} s; the target follows the source");
        return await SetStateAsync(move, MoveState.Copied, cancellationToken).ConfigureAwait(false);
    }

    // copied | frozen | fenced -> synced (a failure unfreezes: back to copied)
    private async Task<Move> FreezeStepAsync(Move move, ReshardTimeouts timeouts, MoveState stopAt, CancellationToken cancellationToken) =>
        await GuardedAsync(move, async () =>
        {
            var source = Shard(move.Source);
            var target = Shard(move.Target);
            var shards = move.VirtualShards;
            if (move.State == MoveState.Copied)
            {
                // The freeze lasts at least as long as the relay's lag (the drain waits for it): start it when the
                // relay is caught up, or anyway after the drain timeout.
                await WaitForRelayAsync(move, source, timeouts.Drain, cancellationToken).ConfigureAwait(false);
                var version = await PublishAsync(document => document.Freeze(shards, frozen: true),
                    $"freeze {ShardMap.Ranges(shards)} (move {move.Id:N})", cancellationToken).ConfigureAwait(false);
                move = await SetStateAsync(move, MoveState.Frozen, cancellationToken).ConfigureAwait(false);
                Say($"freeze: map version {version} freezes {ShardMap.Ranges(shards)}");
                if (stopAt <= MoveState.Frozen)
                {
                    return move;
                }
            }

            if (move.State == MoveState.Frozen)
            {
                var (version, _) = await LatestAsync(cancellationToken).ConfigureAwait(false);
                await WaitForReplicasAsync(move, version, timeouts.Acknowledge, cancellationToken).ConfigureAwait(false);
                var fencedOn = await FenceAsync(source, move, cancellationToken).ConfigureAwait(false);
                move = await SetStateAsync(move with { FencedOn = fencedOn }, MoveState.Fenced, cancellationToken).ConfigureAwait(false);
                Say($"freeze: fenced on '{source.Name}' at {fencedOn:HH:mm:ss.fff} (in-flight writers done; the trigger refuses any change of {ShardMap.Ranges(shards)})");
                if (stopAt <= MoveState.Fenced)
                {
                    return move;
                }
            }

            // fenced: re-clear what came since the copy, drain the outbox, then a marker through the copy.
            var recleared = await ReclearAsync(source, shards, cancellationToken).ConfigureAwait(false);
            if (recleared > 0)
            {
                Say($"freeze: {recleared} more fast-path transfers re-cleared");
            }

            await DrainOutboxAsync(move, source, timeouts.Drain, cancellationToken).ConfigureAwait(false);
            await CatchUpAsync(move, source, target, timeouts.CatchUp, cancellationToken).ConfigureAwait(false);
            return await SetStateAsync(move, MoveState.Synced, cancellationToken).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);

    // synced -> verified
    private async Task<Move> VerifyAsync(Move move, CancellationToken cancellationToken)
    {
        var source = Shard(move.Source);
        var target = Shard(move.Target);
        var shards = move.VirtualShards;
        var report = new StringBuilder();
        var problems = new List<string>();
        foreach (var table in tables.Names)
        {
            var onSource = await ChecksumsAsync(source, table, shards, cancellationToken).ConfigureAwait(false);
            var onTarget = await ChecksumsAsync(target, table, shards, cancellationToken).ConfigureAwait(false);
            var rows = onSource.Values.Sum(value => value.Rows);
            var line = $"{table,-20} {rows,8} rows in {onSource.Count,2} virtual shards";
            if (table == ReshardTables.Inbox)
            {
                line += $" (target {onTarget.Values.Sum(value => value.Rows)}; not compared: retention may delete inbox rows)";
            }
            else
            {
                var differing = onSource.Keys.Union(onTarget.Keys)
                    .Where(key => !onSource.TryGetValue(key, out var a) || !onTarget.TryGetValue(key, out var b) || a != b)
                    .Order().ToList();
                line += differing.Count == 0 ? ", equal on both sides" : $", DIFFERENT in virtual shards {ShardMap.Ranges(differing)}";
                if (differing.Count > 0)
                {
                    problems.Add($"{table} differs in {ShardMap.Ranges(differing)}");
                }
            }

            report.AppendLine(line);
            Say($"verify: {line}");
        }

        foreach (var (what, sql) in new[]
                 {
                     ("ledger sum", "SELECT coalesce(sum(amount_minor), 0) FROM ledger_entries WHERE vshard = ANY(@m)"),
                     ("clearing", "SELECT coalesce(sum(amount_minor), 0) FROM ledger_entries WHERE vshard = ANY(@m) AND account = 'Clearing'"),
                     ("wallet balances", "SELECT coalesce(sum(balance_minor), 0) FROM wallets WHERE vshard = ANY(@m)"),
                     ("wallets", "SELECT count(*) FROM wallets WHERE vshard = ANY(@m)"),
                 })
        {
            var onSource = await ScalarAsync<decimal>(source.ConnectionString!, sql, cancellationToken, Shards(shards)).ConfigureAwait(false);
            var onTarget = await ScalarAsync<decimal>(target.ConnectionString!, sql, cancellationToken, Shards(shards)).ConfigureAwait(false);
            var line = $"{what}: source {onSource}, target {onTarget}";
            if (onSource != onTarget)
            {
                problems.Add(line);
            }

            if (what == "ledger sum" && onSource != 0)
            {
                problems.Add($"the moving virtual shards' ledger does not sum to zero ({onSource}): a posting straddles the boundary");
            }

            report.AppendLine(line);
            Say($"verify: {line}");
        }

        if (problems.Count > 0)
        {
            throw new ReshardStepFailedException($"Verification failed: {string.Join("; ", problems)}.");
        }

        await ExecuteAsync(catalog.ConnectionString, "UPDATE reshard_moves SET report = @r WHERE id = @id", cancellationToken,
            p => { p.AddWithValue("r", report.ToString()); p.AddWithValue("id", move.Id); }).ConfigureAwait(false);
        return await SetStateAsync(move, MoveState.Verified, cancellationToken).ConfigureAwait(false);
    }

    // verified -> switched: the copy stops, the fences swap, the map points at the target (still frozen).
    private async Task<Move> SwitchAsync(Move move, ReshardTimeouts timeouts, CancellationToken cancellationToken)
    {
        var source = Shard(move.Source);
        var target = Shard(move.Target);
        var shards = move.VirtualShards;
        await DropReplicationAsync(move, source, target, cancellationToken).ConfigureAwait(false);
        Say($"flip: subscription, slot and publication {move.ObjectName} dropped");

        await ExecuteAsync(target.ConnectionString!, "DELETE FROM reshard_fences WHERE vshard = ANY(@m)", cancellationToken, Shards(shards)).ConfigureAwait(false);
        await ExecuteAsync(source.ConnectionString!,
            """
            INSERT INTO reshard_fences (vshard, move_id, kind) SELECT unnest(@m), @id, 'moved'
            ON CONFLICT (vshard) DO UPDATE SET move_id = excluded.move_id, kind = 'moved', created_on = now()
            """, cancellationToken, Shards(shards, p => p.AddWithValue("id", move.Id))).ConfigureAwait(false);

        var version = await PublishAsync(document => document.Assign(shards, target.Name).Freeze(shards, frozen: true),
            $"flip {ShardMap.Ranges(shards)} to {target.Name} (move {move.Id:N})", cancellationToken).ConfigureAwait(false);
        Say($"flip: map version {version} puts {ShardMap.Ranges(shards)} on '{target.Name}' (still frozen)");
        await WaitForReplicasAsync(move, version, timeouts.Acknowledge, cancellationToken).ConfigureAwait(false);
        return await SetStateAsync(move, MoveState.Switched, cancellationToken).ConfigureAwait(false);
    }

    // switched -> live
    private async Task<Move> GoLiveAsync(Move move, ReshardTimeouts timeouts, CancellationToken cancellationToken)
    {
        var version = await PublishAsync(document => document.Freeze(move.VirtualShards, frozen: false),
            $"unfreeze {ShardMap.Ranges(move.VirtualShards)} (move {move.Id:N})", cancellationToken).ConfigureAwait(false);
        Say($"flip: map version {version} unfreezes {ShardMap.Ranges(move.VirtualShards)} on '{move.Target}'");
        await WaitForReplicasAsync(move, version, timeouts.Acknowledge, cancellationToken).ConfigureAwait(false);
        return await SetStateAsync(move, MoveState.Live, cancellationToken).ConfigureAwait(false);
    }

    // live -> done: the source's old copy goes (it stays fenced: "moved").
    private async Task<Move> CleanupAsync(Move move, CancellationToken cancellationToken)
    {
        var source = Shard(move.Source);
        var shards = move.VirtualShards;
        foreach (var table in tables.Names)
        {
            var deleted = await DeleteInBatchesAsync(move, source, table, shards, cancellationToken).ConfigureAwait(false);
            Say($"cleanup: {deleted} rows of {table} deleted on '{source.Name}'");
        }

        foreach (var table in tables.Names)
        {
            await WithLockRetryAsync(() => ExecuteAsync(source.ConnectionString!,
                $"SET LOCAL lock_timeout = '2s'; ALTER TABLE {table} REPLICA IDENTITY DEFAULT", cancellationToken, transaction: true), cancellationToken).ConfigureAwait(false);
            await CompactAsync(source, table, cancellationToken).ConfigureAwait(false);
        }

        foreach (var shard in new[] { source, Shard(move.Target) })
        {
            await ExecuteAsync(shard.ConnectionString!, "DELETE FROM reshard_marks WHERE move_id = @id", cancellationToken,
                p => p.AddWithValue("id", move.Id)).ConfigureAwait(false);
        }

        return await SetStateAsync(move, MoveState.Done, cancellationToken).ConfigureAwait(false);
    }

    // ---- rollback -------------------------------------------------------------------------------------------------------

    private async Task<int> RollbackAsync(CancellationToken cancellationToken)
    {
        if (await ActiveMoveAsync(cancellationToken).ConfigureAwait(false) is not { } move)
        {
            throw new ReshardException("No move is active.");
        }

        if (move.State >= MoveState.Switched)
        {
            throw new ReshardException(
                $"Move {move.Id:N} is {ReshardCommandLine.Name(move.State)}: the map already points at '{move.Target}'. Finish it ('move'), then move the virtual shards back with a new move.");
        }

        await TakeLeaseAsync(move, cancellationToken).ConfigureAwait(false);
        try
        {
            var source = Shard(move.Source);
            var target = Shard(move.Target);
            await UnfreezeAsync(move, cancellationToken).ConfigureAwait(false);
            await DropReplicationAsync(move, source, target, cancellationToken).ConfigureAwait(false);
            foreach (var table in tables.Names)
            {
                var deleted = await DeleteInBatchesAsync(move, target, table, move.VirtualShards, cancellationToken).ConfigureAwait(false);
                if (deleted > 0)
                {
                    Say($"rollback: {deleted} copied rows of {table} deleted on '{target.Name}'");
                }

                await WithLockRetryAsync(() => ExecuteAsync(source.ConnectionString!,
                    $"SET LOCAL lock_timeout = '2s'; ALTER TABLE {table} REPLICA IDENTITY DEFAULT", cancellationToken, transaction: true), cancellationToken).ConfigureAwait(false);
            }

            foreach (var shard in new[] { source, target })
            {
                await ExecuteAsync(shard.ConnectionString!, "DELETE FROM reshard_marks WHERE move_id = @id", cancellationToken,
                    p => p.AddWithValue("id", move.Id)).ConfigureAwait(false);
            }

            await SetStateAsync(move, MoveState.RolledBack, cancellationToken).ConfigureAwait(false);
            Say($"rollback: move {move.Id:N} undone; {ShardMap.Ranges(move.VirtualShards)} stay on '{move.Source}'");
            return 0;
        }
        finally
        {
            await ReleaseLeaseAsync(move, CancellationToken.None).ConfigureAwait(false);
        }
    }

    // ---- status ---------------------------------------------------------------------------------------------------------

    private async Task<int> StatusAsync(CancellationToken cancellationToken)
    {
        var (version, document) = await LatestAsync(cancellationToken).ConfigureAwait(false);
        var map = maps.Configured.With(version, document);
        Say($"map version {version}: {string.Join("; ", map.Shards.Select(shard => $"{shard.Name}={map.RangesOf(shard)}"))}; frozen: [{document.Frozen}]");
        var last = await QueryMovesAsync("ORDER BY started_on DESC LIMIT 1", cancellationToken).ConfigureAwait(false);
        if (last.FirstOrDefault() is { } move)
        {
            Say($"last move {move.Id:N}: {ShardMap.Ranges(move.VirtualShards)} {move.Source} -> {move.Target}, state {ReshardCommandLine.Name(move.State)}"
                + (move.LastError is { } error ? $", last error: {error}" : string.Empty));
        }

        await SayReplicasAsync(cancellationToken).ConfigureAwait(false);
        foreach (var shard in map.Shards)
        {
            var owned = map.OwnedBy(shard);
            Say($"shard '{shard.Name}' holds {map.RangesOf(shard)}:");
            var fences = await QueryAsync(shard.ConnectionString!, "SELECT kind, array_agg(vshard ORDER BY vshard)::smallint[] FROM reshard_fences GROUP BY kind",
                reader => $"{reader.GetString(0)} {ShardMap.Ranges(reader.GetFieldValue<short[]>(1).Select(value => (int)value))}", cancellationToken).ConfigureAwait(false);
            if (fences.Count > 0)
            {
                Say($"  fences: {string.Join("; ", fences)}");
            }

            foreach (var table in tables.Names)
            {
                var rows = await QueryAsync(shard.ConnectionString!,
                    $"SELECT vshard, count(*) FROM {table} WHERE vshard IS NOT NULL GROUP BY vshard ORDER BY vshard",
                    reader => (VShard: (int)reader.GetInt16(0), Rows: reader.GetInt64(1)), cancellationToken).ConfigureAwait(false);
                var stray = rows.Where(row => owned is not null && !owned.Contains((short)row.VShard)).ToList();
                Say($"  {table,-20} {rows.Sum(row => row.Rows),8} rows in virtual shards {ShardMap.Ranges(rows.Select(row => row.VShard)),-24}"
                    + (stray.Count > 0 ? $" ({stray.Sum(row => row.Rows)} rows of virtual shards it does not hold: {ShardMap.Ranges(stray.Select(row => row.VShard))})" : string.Empty));
            }
        }

        return 0;
    }

    // ---- steps' parts -------------------------------------------------------------------------------------------------

    // A step between the freeze and the flip that fails unfreezes, so the moving virtual shards never stay frozen.
    private async Task<Move> GuardedAsync(Move move, Func<Task<Move>> step, CancellationToken cancellationToken)
    {
        try
        {
            return await step().ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is ReshardStepFailedException or TimeoutException or DbException && !cancellationToken.IsCancellationRequested)
        {
            Say($"FAILED at '{ReshardCommandLine.Name(move.State)}': {failure.Message}");
            var current = await FindMoveAsync(move.Id, cancellationToken).ConfigureAwait(false) ?? move;
            await UnfreezeAsync(current, cancellationToken).ConfigureAwait(false);
            await ExecuteAsync(catalog.ConnectionString, "UPDATE reshard_moves SET last_error = @e WHERE id = @id", cancellationToken,
                p => { p.AddWithValue("e", failure.Message); p.AddWithValue("id", move.Id); }).ConfigureAwait(false);
            throw new ReshardStepFailedException($"{failure.Message} The virtual shards are unfrozen; the copy keeps following. Run 'move' again, or 'rollback'.", failure);
        }
    }

    // Frozen or fenced -> copied: the fence rows of this move go, the map unfreezes (if it still points at the source).
    private async Task UnfreezeAsync(Move move, CancellationToken cancellationToken)
    {
        var source = Shard(move.Source);
        await ExecuteAsync(source.ConnectionString!, "DELETE FROM reshard_fences WHERE move_id = @id AND kind = 'frozen'", cancellationToken,
            p => p.AddWithValue("id", move.Id)).ConfigureAwait(false);
        var (_, document) = await LatestAsync(cancellationToken).ConfigureAwait(false);
        if (ShardMap.Parse(document.Frozen).Intersect(move.VirtualShards).Any())
        {
            var version = await PublishAsync(current => current.Freeze(move.VirtualShards, frozen: false),
                $"unfreeze {ShardMap.Ranges(move.VirtualShards)} (move {move.Id:N} undone or retried)", cancellationToken).ConfigureAwait(false);
            Say($"unfrozen: map version {version}");
        }

        if (move.State is MoveState.Frozen or MoveState.Fenced or MoveState.Synced or MoveState.Verified)
        {
            await SetStateAsync(move with { FencedOn = null }, MoveState.Copied, cancellationToken).ConfigureAwait(false);
        }
    }

    // The fence: lock the tables (in-flight writers finish, new ones queue for a moment), add the fence rows, commit.
    private async Task<DateTime> FenceAsync(PhysicalShard source, Move move, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var connection = new NpgsqlConnection(source.ConnectionString);
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                await using (var lockTables = new NpgsqlCommand(
                                 $"SET LOCAL lock_timeout = '2s'; LOCK TABLE {string.Join(", ", tables.Names)} IN SHARE ROW EXCLUSIVE MODE",
                                 connection, transaction))
                {
                    await lockTables.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }

                DateTime fencedOn;
                await using (var fence = new NpgsqlCommand(
                                 """
                                 INSERT INTO reshard_fences (vshard, move_id, kind) SELECT unnest(@m), @id, 'frozen'
                                 ON CONFLICT (vshard) DO UPDATE SET move_id = excluded.move_id, kind = 'frozen', created_on = now();
                                 SELECT clock_timestamp();
                                 """, connection, transaction))
                {
                    Shards(move.VirtualShards, p => p.AddWithValue("id", move.Id))(fence.Parameters);
                    fencedOn = (DateTime)(await fence.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
                }

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return fencedOn;
            }
            catch (PostgresException locked) when (locked.SqlState == PostgresErrorCodes.LockNotAvailable && attempt < 10)
            {
                Say($"freeze: the tables are busy (attempt {attempt}); trying again");
            }
        }
    }

    private async Task DrainOutboxAsync(Move move, PhysicalShard source, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var started = clock.GetUtcNow();
        while (true)
        {
            var left = await OutboxBacklogAsync(source, move.FencedOn, cancellationToken).ConfigureAwait(false);
            if (left == 0)
            {
                Say($"freeze: the source outbox holds nothing from before the fence (drained in {(clock.GetUtcNow() - started).TotalSeconds:F1} s)");
                return;
            }

            if (clock.GetUtcNow() - started > timeout)
            {
                throw new ReshardStepFailedException($"The source outbox still holds {left} messages from before the fence after {timeout}: is the relay running?");
            }

            await RenewLeaseAsync(move, cancellationToken).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromMilliseconds(200), clock, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task WaitForRelayAsync(Move move, PhysicalShard source, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var started = clock.GetUtcNow();
        while (true)
        {
            var lag = await ScalarAsync<double>(source.ConnectionString!,
                """
                SELECT coalesce(extract(epoch FROM clock_timestamp() - min("OccurredOnUtc")), 0)::float8 FROM outbox_messages
                WHERE "PublishedOnUtc" IS NULL AND "DeadLetteredOnUtc" IS NULL
                """, cancellationToken).ConfigureAwait(false);
            if (lag <= 2)
            {
                Say($"freeze: the source relay is {lag:F1} s behind");
                return;
            }

            if (clock.GetUtcNow() - started > timeout)
            {
                Say($"freeze: the source relay is still {lag:F0} s behind after {timeout}; freezing anyway (the drain waits for it)");
                return;
            }

            await RenewLeaseAsync(move, cancellationToken).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromMilliseconds(500), clock, cancellationToken).ConfigureAwait(false);
        }
    }

    // A marker row through the publication: once the target has it, it has every change committed before it.
    private async Task CatchUpAsync(Move move, PhysicalShard source, PhysicalShard target, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var mark = await ScalarAsync<int>(source.ConnectionString!,
            "INSERT INTO reshard_marks (move_id, mark) SELECT @id, coalesce(max(mark), 0) + 1 FROM reshard_marks WHERE move_id = @id RETURNING mark",
            cancellationToken, p => p.AddWithValue("id", move.Id)).ConfigureAwait(false);
        var started = clock.GetUtcNow();
        while (await ScalarAsync<long>(target.ConnectionString!, "SELECT count(*) FROM reshard_marks WHERE move_id = @id AND mark = @mark",
                   cancellationToken, p => { p.AddWithValue("id", move.Id); p.AddWithValue("mark", mark); }).ConfigureAwait(false) == 0)
        {
            if (clock.GetUtcNow() - started > timeout)
            {
                throw new ReshardStepFailedException($"The copy has not caught up after {timeout}.");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), clock, cancellationToken).ConfigureAwait(false);
        }

        Say($"freeze: the copy caught up with the fence in {(clock.GetUtcNow() - started).TotalSeconds:F2} s (marker {mark})");
    }

    private async Task DropReplicationAsync(Move move, PhysicalShard source, PhysicalShard target, CancellationToken cancellationToken)
    {
        var name = move.ObjectName;
        if (await SubscriptionExistsAsync(target, name, cancellationToken).ConfigureAwait(false))
        {
            await ExecuteAsync(target.ConnectionString!, $"ALTER SUBSCRIPTION {name} DISABLE", cancellationToken).ConfigureAwait(false);
            await ExecuteAsync(target.ConnectionString!, $"ALTER SUBSCRIPTION {name} SET (slot_name = NONE)", cancellationToken).ConfigureAwait(false);
            await ExecuteAsync(target.ConnectionString!, $"DROP SUBSCRIPTION {name}", cancellationToken).ConfigureAwait(false);
        }

        // The walsender of the disabled subscription goes away within moments; the slot can be dropped once it has.
        var started = clock.GetUtcNow();
        while (await ScalarAsync<long>(source.ConnectionString!, "SELECT count(*) FROM pg_replication_slots WHERE slot_name = @n", cancellationToken,
                   p => p.AddWithValue("n", name)).ConfigureAwait(false) > 0)
        {
            try
            {
                await ExecuteAsync(source.ConnectionString!,
                    "SELECT pg_drop_replication_slot(slot_name) FROM pg_replication_slots WHERE slot_name = @n AND NOT active", cancellationToken,
                    p => p.AddWithValue("n", name)).ConfigureAwait(false);
            }
            catch (PostgresException busy) when (busy.SqlState == PostgresErrorCodes.ObjectInUse && clock.GetUtcNow() - started < TimeSpan.FromSeconds(30))
            {
            }

            await Task.Delay(TimeSpan.FromMilliseconds(200), clock, cancellationToken).ConfigureAwait(false);
            if (clock.GetUtcNow() - started > TimeSpan.FromSeconds(30))
            {
                throw new ReshardStepFailedException($"The replication slot {name} on '{source.Name}' is still in use.");
            }
        }

        await ExecuteAsync(source.ConnectionString!, $"DROP PUBLICATION IF EXISTS {name}", cancellationToken).ConfigureAwait(false);
    }

    private async Task<long> DeleteInBatchesAsync(Move move, PhysicalShard shard, string table, IReadOnlyList<int> shards, CancellationToken cancellationToken)
    {
        long total = 0;
        while (true)
        {
            var deleted = await ExecuteAsync(shard.ConnectionString!,
                $"DELETE FROM {table} WHERE ctid = ANY(ARRAY(SELECT ctid FROM {table} WHERE vshard = ANY(@m) LIMIT 5000))",
                cancellationToken, Shards(shards), bypass: true).ConfigureAwait(false);
            total += deleted;
            if (deleted == 0)
            {
                return total;
            }

            await RenewLeaseAsync(move, cancellationToken).ConfigureAwait(false);
        }
    }

    // PostgreSQL 19's REPACK (CONCURRENTLY) gives the space back without blocking writers; where it is not there, VACUUM.
    private static async Task CompactAsync(PhysicalShard shard, string table, CancellationToken cancellationToken)
    {
        try
        {
            await ExecuteAsync(shard.ConnectionString!, $"REPACK (CONCURRENTLY) {table}", cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException)
        {
            await ExecuteAsync(shard.ConnectionString!, $"VACUUM (ANALYZE) {table}", cancellationToken).ConfigureAwait(false);
        }
    }

    // Fast-path transfers (one posting, two wallet lines, no clearing) whose two wallets end up on different shards get
    // the clearing lines a two-leg transfer has, each on its wallet's virtual shard, so every shard's ledger still sums to
    // zero; the transfer and its receipt are then counted as through the clearing accounts, as the reconciliation expects.
    private static async Task<long> ReclearAsync(PhysicalShard source, IReadOnlyList<int> shards, CancellationToken cancellationToken) =>
        await QueryAsync(source.ConnectionString!,
            """
            WITH crossing AS (
                SELECT posting_id FROM ledger_entries
                WHERE kind = 'Transfer' AND posting_id IN (SELECT posting_id FROM ledger_entries WHERE vshard = ANY(@m) AND kind = 'Transfer')
                GROUP BY posting_id
                HAVING count(*) FILTER (WHERE account = 'Clearing') = 0
                   AND count(*) FILTER (WHERE account = 'Wallet') = 2
                   AND bool_or(vshard = ANY(@m)) AND bool_or(NOT (vshard = ANY(@m)))),
            lines AS (
                INSERT INTO ledger_entries (id, posting_id, kind, account, wallet_id, amount_minor, currency, created_on, vshard)
                SELECT gen_random_uuid(), e.posting_id, e.kind, 'Clearing', NULL, -e.amount_minor, e.currency, e.created_on, e.vshard
                FROM ledger_entries e JOIN crossing c ON c.posting_id = e.posting_id
                WHERE e.account = 'Wallet'
                RETURNING 1),
            sent AS (UPDATE transfers SET via_clearing = true WHERE id IN (SELECT posting_id FROM crossing) AND NOT via_clearing RETURNING 1),
            received AS (UPDATE transfer_receipts SET via_clearing = true WHERE transfer_id IN (SELECT posting_id FROM crossing) AND NOT via_clearing RETURNING 1)
            SELECT (SELECT count(*) FROM crossing), (SELECT count(*) FROM lines), (SELECT count(*) FROM sent), (SELECT count(*) FROM received)
            """,
            reader => reader.GetInt64(0), cancellationToken, Shards(shards), bypass: true).ConfigureAwait(false) is [var count] ? count : 0;

    private static Task<long> CrossingAsync(PhysicalShard source, IReadOnlyList<int> shards, CancellationToken cancellationToken) =>
        ScalarAsync<long>(source.ConnectionString!,
            """
            SELECT count(*) FROM (
                SELECT posting_id FROM ledger_entries
                WHERE kind = 'Transfer' AND posting_id IN (SELECT posting_id FROM ledger_entries WHERE vshard = ANY(@m) AND kind = 'Transfer')
                GROUP BY posting_id
                HAVING count(*) FILTER (WHERE account = 'Clearing') = 0 AND count(*) FILTER (WHERE account = 'Wallet') = 2
                   AND bool_or(vshard = ANY(@m)) AND bool_or(NOT (vshard = ANY(@m)))) AS crossing
            """, cancellationToken, Shards(shards));

    // Ids from before sharding (not UUIDv8: the version digit is the 15th character of the text form) of the moving rows.
    private const string LegacyIds = """
        SELECT id, vshard FROM wallets WHERE vshard = ANY(@m) AND substr(id::text, 15, 1) <> '8'
        UNION ALL SELECT id, vshard FROM top_ups WHERE vshard = ANY(@m) AND substr(id::text, 15, 1) <> '8'
        UNION ALL SELECT id, vshard FROM transfers WHERE vshard = ANY(@m) AND substr(id::text, 15, 1) <> '8'
        UNION ALL SELECT id, vshard FROM withdrawals WHERE vshard = ANY(@m) AND substr(id::text, 15, 1) <> '8'
        """;

    private static Task<int> RegisterLegacyIdsAsync(PhysicalShard source, IReadOnlyList<int> shards, CancellationToken cancellationToken) =>
        ExecuteAsync(source.ConnectionString!, $"INSERT INTO legacy_ids (id, vshard) {LegacyIds} ON CONFLICT (id) DO NOTHING", cancellationToken, Shards(shards));

    private static Task<long> LegacyCountAsync(PhysicalShard source, IReadOnlyList<int> shards, CancellationToken cancellationToken) =>
        ScalarAsync<long>(source.ConnectionString!, $"SELECT count(*) FROM ({LegacyIds}) AS ids", cancellationToken, Shards(shards));

    private static Task<long> CountAsync(PhysicalShard shard, string table, IReadOnlyList<int> shards, CancellationToken cancellationToken) =>
        ScalarAsync<long>(shard.ConnectionString!, $"SELECT count(*) FROM {table} WHERE vshard = ANY(@m)", cancellationToken, Shards(shards));

    private static async Task<Dictionary<int, (long Rows, decimal Sum)>> ChecksumsAsync(
        PhysicalShard shard, string table, IReadOnlyList<int> shards, CancellationToken cancellationToken) =>
        (await QueryAsync(shard.ConnectionString!,
            $"SELECT t.vshard, count(*), coalesce(sum(hashtextextended(t::text, 0)::numeric), 0) FROM {table} t WHERE t.vshard = ANY(@m) GROUP BY t.vshard",
            reader => (VShard: (int)reader.GetInt16(0), Rows: reader.GetInt64(1), Sum: reader.GetDecimal(2)), cancellationToken, Shards(shards), utc: true)
            .ConfigureAwait(false))
        .ToDictionary(row => row.VShard, row => (row.Rows, row.Sum));

    private static Task<long> OutboxBacklogAsync(PhysicalShard shard, DateTime? before, CancellationToken cancellationToken) =>
        ScalarAsync<long>(shard.ConnectionString!,
            """
            SELECT count(*) FROM outbox_messages
            WHERE "PublishedOnUtc" IS NULL AND "DeadLetteredOnUtc" IS NULL
              AND (@before::timestamptz IS NULL OR "OccurredOnUtc" <= @before::timestamptz + interval '2 seconds')
            """, cancellationToken,
            p => p.Add(new NpgsqlParameter("before", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = (object?)before ?? DBNull.Value }));

    private static async Task<bool> SubscriptionExistsAsync(PhysicalShard target, string name, CancellationToken cancellationToken) =>
        await ScalarAsync<long>(target.ConnectionString!, "SELECT count(*) FROM pg_subscription WHERE subname = @n", cancellationToken,
            p => p.AddWithValue("n", name)).ConfigureAwait(false) > 0;

    private async Task PreflightAsync(ShardMap map, IReadOnlyList<int> shards, PhysicalShard source, PhysicalShard target, bool resuming, CancellationToken cancellationToken)
    {
        var problems = new List<string>();
        if (source.Name == target.Name)
        {
            problems.Add("the source and the target are the same shard");
        }

        var elsewhere = shards.Where(shard => map[VirtualShard.Restore(shard)].Name != source.Name).ToList();
        if (elsewhere.Count > 0 && !resuming)
        {
            problems.Add($"virtual shards {ShardMap.Ranges(elsewhere)} are not on '{source.Name}'");
        }

        var frozen = shards.Where(shard => map.IsFrozen(VirtualShard.Restore(shard))).ToList();
        if (frozen.Count > 0 && !resuming)
        {
            problems.Add($"virtual shards {ShardMap.Ranges(frozen)} are frozen (another move?)");
        }

        if (source.ReplicationConnectionString is null)
        {
            problems.Add($"shard '{source.Name}' has no ReplicationConnectionString (a direct connection to its server)");
        }

        var walLevel = await ScalarAsync<string>(source.ConnectionString!, "SELECT current_setting('wal_level')", cancellationToken).ConfigureAwait(false);
        if (walLevel != "logical")
        {
            problems.Add($"'{source.Name}' has wal_level={walLevel}; logical replication needs wal_level=logical");
        }

        if (!await ScalarAsync<bool>(source.ConnectionString!,
                "SELECT rolsuper OR rolreplication FROM pg_roles WHERE rolname = current_user", cancellationToken).ConfigureAwait(false))
        {
            problems.Add($"the role on '{source.Name}' lacks REPLICATION (it opens the replication slot)");
        }

        if (!await ScalarAsync<bool>(target.ConnectionString!,
                "SELECT rolsuper OR pg_has_role(current_user, 'pg_create_subscription', 'MEMBER') FROM pg_roles WHERE rolname = current_user",
                cancellationToken).ConfigureAwait(false))
        {
            problems.Add($"the role on '{target.Name}' is not a member of pg_create_subscription");
        }

        if (!resuming)
        {
            foreach (var table in tables.Names)
            {
                if (await CountAsync(target, table, shards, cancellationToken).ConfigureAwait(false) is > 0 and var found)
                {
                    problems.Add($"the target already holds {found} rows of {table} in these virtual shards");
                }
            }
        }

        foreach (var problem in problems)
        {
            Say($"  problem: {problem}");
        }

        if (problems.Count > 0)
        {
            throw new ReshardException($"{problems.Count} problem(s); nothing was changed.");
        }

        Say($"  checks: wal_level=logical on '{source.Name}', privileges ok, nothing of these virtual shards on '{target.Name}'");
    }

    private (IReadOnlyList<int> Shards, PhysicalShard Source, PhysicalShard Target) Resolve(ReshardRequest request, ShardMap map)
    {
        if (request.VirtualShards is not { Count: > 0 } shards || request.To is null)
        {
            throw new ReshardException("Name the virtual shards (--vshards) and the target shard (--to).");
        }

        var target = Shard(request.To);
        var holders = shards.Select(shard => map[VirtualShard.Restore(shard)].Name).Distinct().ToList();
        var source = request.From is { } from ? Shard(from)
            : holders.Count == 1 ? Shard(holders[0])
            : throw new ReshardException($"The virtual shards are on {string.Join(" and ", holders)}: move one shard's at a time (--from).");
        return (shards, source, target);
    }

    private PhysicalShard Shard(string name) =>
        maps.Configured.Find(name) is { ConnectionString: not null } shard
            ? shard
            : throw new ReshardException($"Shard '{name}' is not configured (Wallet:Sharding:Shards).");

    // ---- map and replicas ----------------------------------------------------------------------------------------------

    private async Task<(int Version, ShardMapDocument Document)> LatestAsync(CancellationToken cancellationToken) =>
        await catalog.ReadLatestAsync(cancellationToken).ConfigureAwait(false)
        ?? throw new ReshardException("The shard map catalog is empty: run wallet-migrate first (it seeds it).");

    // A new map version from the newest one (optimistic: a concurrent change makes it try again). Also put in force here.
    private async Task<int> PublishAsync(Func<ShardMapDocument, ShardMapDocument> change, string note, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var (version, document) = await LatestAsync(cancellationToken).ConfigureAwait(false);
            var next = change(document);
            if (next.ToJson() == document.ToJson())
            {
                maps.Apply(version, document);
                return version;
            }

            maps.Configured.With(version + 1, next); // valid, or it throws before anything is stored
            if (await catalog.PublishAsync(version, version + 1, next, note, cancellationToken).ConfigureAwait(false))
            {
                maps.Apply(version + 1, next);
                return version + 1;
            }
        }

        throw new ReshardStepFailedException("The shard map kept changing under the tool.");
    }

    private async Task WaitForReplicasAsync(Move move, int version, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var started = clock.GetUtcNow();
        while (true)
        {
            var live = await catalog.LiveAcknowledgementsAsync(LiveWindow, cancellationToken).ConfigureAwait(false);
            var behind = live.Where(ack => ack.Version < version).ToList();
            if (behind.Count == 0)
            {
                Say($"  {live.Count} live replica(s) use map version {version} or newer ({(clock.GetUtcNow() - started).TotalSeconds:F1} s)");
                return;
            }

            if (clock.GetUtcNow() - started > timeout)
            {
                throw new ReshardStepFailedException(
                    $"Replicas still on an older map after {timeout}: {string.Join(", ", behind.Select(ack => $"{ack.Service} {ack.Instance} v{ack.Version}"))}.");
            }

            await RenewLeaseAsync(move, cancellationToken).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromMilliseconds(200), clock, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task SayReplicasAsync(CancellationToken cancellationToken)
    {
        var live = await catalog.LiveAcknowledgementsAsync(LiveWindow, cancellationToken).ConfigureAwait(false);
        Say($"  live replicas: {(live.Count == 0 ? "none" : string.Join(", ", live.Select(ack => $"{ack.Service}@{ack.Instance.Split(':')[0]} v{ack.Version}")))}");
    }

    // ---- moves in the catalog ------------------------------------------------------------------------------------------

    private async Task<Move?> ActiveMoveAsync(CancellationToken cancellationToken) =>
        (await QueryMovesAsync("WHERE state NOT IN ('done', 'rolled_back')", cancellationToken).ConfigureAwait(false)).SingleOrDefault();

    private async Task<Move?> FindMoveAsync(Guid id, CancellationToken cancellationToken) =>
        (await QueryMovesAsync($"WHERE id = {Quote(id.ToString())}::uuid", cancellationToken).ConfigureAwait(false)).SingleOrDefault();

    private Task<List<Move>> QueryMovesAsync(string where, CancellationToken cancellationToken) =>
        QueryAsync(catalog.ConnectionString,
            $"SELECT id, vshards, source, target, state, fenced_on, last_error FROM reshard_moves {where}",
            reader => new Move(
                reader.GetGuid(0), ShardMap.Parse(reader.GetString(1)), reader.GetString(2), reader.GetString(3),
                ReshardCommandLine.ParseState(reader.GetString(4)),
                reader.IsDBNull(5) ? null : reader.GetDateTime(5),
                reader.IsDBNull(6) ? null : reader.GetString(6)),
            cancellationToken);

    private async Task<Move> CreateMoveAsync(IReadOnlyList<int> shards, PhysicalShard source, PhysicalShard target, CancellationToken cancellationToken)
    {
        var move = new Move(Guid.NewGuid(), shards, source.Name, target.Name, MoveState.Copying, null, null);
        try
        {
            await ExecuteAsync(catalog.ConnectionString,
                "INSERT INTO reshard_moves (id, vshards, source, target, state) VALUES (@id, @v, @s, @t, 'copying')", cancellationToken,
                p =>
                {
                    p.AddWithValue("id", move.Id);
                    p.AddWithValue("v", ShardMap.Ranges(shards));
                    p.AddWithValue("s", source.Name);
                    p.AddWithValue("t", target.Name);
                }).ConfigureAwait(false);
        }
        catch (PostgresException exists) when (exists.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new ReshardException("Another move was started at the same moment.");
        }

        return move;
    }

    private async Task<Move> SetStateAsync(Move move, MoveState state, CancellationToken cancellationToken)
    {
        var next = move with { State = state };
        await ExecuteAsync(catalog.ConnectionString,
            """
            UPDATE reshard_moves SET state = @state, fenced_on = @fenced, updated_on = now(),
                finished_on = CASE WHEN @state IN ('done', 'rolled_back') THEN now() END,
                last_error = CASE WHEN @state IN ('copied') THEN last_error END
            WHERE id = @id
            """, cancellationToken,
            p =>
            {
                p.AddWithValue("state", ReshardCommandLine.Name(state));
                p.Add(new NpgsqlParameter("fenced", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = (object?)next.FencedOn ?? DBNull.Value });
                p.AddWithValue("id", move.Id);
            }).ConfigureAwait(false);
        Say($"state: {ReshardCommandLine.Name(state)}");
        return next;
    }

    private async Task TakeLeaseAsync(Move move, CancellationToken cancellationToken)
    {
        var started = clock.GetUtcNow();
        while (!await TryLeaseAsync(move, cancellationToken).ConfigureAwait(false))
        {
            if (clock.GetUtcNow() - started > LeaseLength + TimeSpan.FromSeconds(10))
            {
                throw new ReshardException("Another wallet-reshard holds this move.");
            }

            Say("waiting for another wallet-reshard's lease on this move to end (a run that stopped keeps it for up to a minute)");
            await Task.Delay(TimeSpan.FromSeconds(5), clock, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task RenewLeaseAsync(Move move, CancellationToken cancellationToken)
    {
        if (!await TryLeaseAsync(move, cancellationToken).ConfigureAwait(false))
        {
            throw new ReshardStepFailedException("This run lost the move's lease to another wallet-reshard.");
        }
    }

    private async Task<bool> TryLeaseAsync(Move move, CancellationToken cancellationToken) =>
        await ExecuteAsync(catalog.ConnectionString,
            """
            UPDATE reshard_moves SET lease_owner = @me, lease_until = now() + make_interval(secs => @secs)
            WHERE id = @id AND (lease_owner IS NULL OR lease_owner = @me OR lease_until < now())
            """, cancellationToken,
            p =>
            {
                p.AddWithValue("me", _runner);
                p.AddWithValue("secs", LeaseLength.TotalSeconds);
                p.AddWithValue("id", move.Id);
            }).ConfigureAwait(false) == 1;

    private async Task ReleaseLeaseAsync(Move move, CancellationToken cancellationToken)
    {
        try
        {
            await ExecuteAsync(catalog.ConnectionString, "UPDATE reshard_moves SET lease_owner = NULL, lease_until = NULL WHERE id = @id AND lease_owner = @me",
                cancellationToken, p => { p.AddWithValue("id", move.Id); p.AddWithValue("me", _runner); }).ConfigureAwait(false);
        }
        catch (DbException)
        {
            // It expires on its own.
        }
    }

    private async Task WithLockRetryAsync(Func<Task> statement, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await statement().ConfigureAwait(false);
                return;
            }
            catch (PostgresException locked) when (locked.SqlState == PostgresErrorCodes.LockNotAvailable && attempt < 10)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt), clock, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private void Say(string line) =>
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{clock.GetUtcNow():HH:mm:ss.fff} {line}"));

    /// <summary>A move as the catalog holds it.</summary>
    internal sealed record Move(Guid Id, IReadOnlyList<int> VirtualShards, string Source, string Target, MoveState State, DateTime? FencedOn, string? LastError)
    {
        /// <summary>The publication, slot and subscription of the move.</summary>
        public string ObjectName => $"wallet_reshard_{Id:N}"[..23];
    }
}

/// <summary>The tool refused to start (a bad request, a precondition): nothing was changed.</summary>
public sealed class ReshardException : Exception
{
    public ReshardException() { }

    public ReshardException(string message) : base(message) { }

    public ReshardException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>A step failed; the move is left in a state a resume or a rollback continues from.</summary>
public sealed class ReshardStepFailedException : Exception
{
    public ReshardStepFailedException() { }

    public ReshardStepFailedException(string message) : base(message) { }

    public ReshardStepFailedException(string message, Exception innerException) : base(message, innerException) { }
}
