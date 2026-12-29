using System.Globalization;

namespace Wallet.Infrastructure.Sharding.Resharding;

/// <summary>Where a move is (<c>reshard_moves.state</c>), in order. A move goes forward one state at a time.</summary>
public enum MoveState
{
    /// <summary>Registered; the copy (publication, slot, subscription, initial sync) is being set up.</summary>
    Copying,

    /// <summary>The target holds a copy kept up to date by logical replication; nothing is frozen.</summary>
    Copied,

    /// <summary>The map freezes the virtual shards and every live replica follows it (commands answer 503).</summary>
    Frozen,

    /// <summary>The source's fence refuses any change of them; in-flight transactions have ended.</summary>
    Fenced,

    /// <summary>Fast-path transfers across the boundary re-cleared, the source's outbox drained, the copy caught up.</summary>
    Synced,

    /// <summary>Rows, checksums and money compared equal on both sides.</summary>
    Verified,

    /// <summary>The copy stopped, the map points at the target, still frozen; every replica follows.</summary>
    Switched,

    /// <summary>Unfrozen on the target: the move is in force.</summary>
    Live,

    /// <summary>The source's old copy deleted.</summary>
    Done,

    /// <summary>Undone before the switch: nothing moved.</summary>
    RolledBack,
}

/// <summary>A run of <c>wallet-reshard</c>, from the command line (<c>--reshard &lt;verb&gt; [options]</c>).</summary>
/// <param name="Verb"><c>plan</c>, <c>copy</c>, <c>freeze</c>, <c>verify</c>, <c>flip</c>, <c>cleanup</c>, <c>move</c>, <c>status</c> or <c>rollback</c>.</param>
public sealed record ReshardRequest(
    string Verb,
    IReadOnlyList<int>? VirtualShards,
    string? From,
    string? To,
    MoveState? Until,
    bool DryRun,
    ReshardTimeouts Timeouts)
{
    /// <summary>Where a verb stops: <c>copy</c> once copied, <c>freeze</c> once synced, <c>verify</c>, <c>flip</c> once live, <c>move</c>/<c>cleanup</c> done.</summary>
    public MoveState StopAt => Until ?? Verb switch
    {
        "copy" => MoveState.Copied,
        "freeze" => MoveState.Synced,
        "verify" => MoveState.Verified,
        "flip" => MoveState.Live,
        _ => MoveState.Done,
    };
}

/// <summary>How long the steps of a move may wait.</summary>
public sealed record ReshardTimeouts(TimeSpan Copy, TimeSpan Acknowledge, TimeSpan Drain, TimeSpan CatchUp)
{
    public static readonly ReshardTimeouts Default = new(TimeSpan.FromMinutes(10), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(60));
}

/// <summary>
/// The <c>--reshard</c> switch of Wallet.API (compose's one-shot <c>wallet-reshard</c>): everything after it is the
/// tool's, everything before it the host's.
/// </summary>
public static class ReshardCommandLine
{
    public const string Switch = "--reshard";

    public static readonly string[] Verbs = ["plan", "copy", "freeze", "verify", "flip", "cleanup", "move", "status", "rollback"];

    public const string Usage = """
        wallet-reshard: moves virtual shards between Wallet's physical shards (docs/design/11-postgres-sharding-plan.md, section 6)

          --reshard plan     --vshards 32-63 --to wallet_02 [--from wallet]   what a move would do; changes nothing
          --reshard move     --vshards 32-63 --to wallet_02 [--from wallet]   the whole move, or the rest of the active one
          --reshard copy | freeze | verify | flip | cleanup                    the active move up to that step
          --reshard status                                                    the active (or last) move, the map, the replicas
          --reshard rollback                                                  undo the active move (only before its flip)

          --until <state>      stop once the move reaches it (copied, frozen, fenced, synced, verified, switched, live, done)
          --dry-run            with move: same as plan
          --copy-timeout <s>   initial copy (600)   --ack-timeout <s>  replicas following a map change (30)
          --drain-timeout <s>  source outbox (60)   --catch-up-timeout <s>  copy catching up after the fence (60)
        """;

    /// <summary>Whether <paramref name="args"/> hold the switch; <paramref name="hostArgs"/> are the arguments before it.</summary>
    /// <exception cref="ArgumentException">The tool's arguments are not valid (the message says why).</exception>
    public static bool TryParse(string[] args, out ReshardRequest? request, out string[] hostArgs)
    {
        ArgumentNullException.ThrowIfNull(args);
        var at = Array.FindIndex(args, arg => string.Equals(arg, Switch, StringComparison.OrdinalIgnoreCase));
        if (at < 0)
        {
            request = null;
            hostArgs = args;
            return false;
        }

        hostArgs = args[..at];
        request = Parse(args[(at + 1)..]);
        return true;
    }

    public static ReshardRequest Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Count == 0 || !Verbs.Contains(args[0]))
        {
            throw new ArgumentException($"Name a verb: {string.Join(", ", Verbs)}.");
        }

        IReadOnlyList<int>? virtualShards = null;
        string? from = null, to = null;
        MoveState? until = null;
        var dryRun = false;
        var timeouts = ReshardTimeouts.Default;
        for (var i = 1; i < args.Count; i++)
        {
            switch (args[i])
            {
                case "--vshards": virtualShards = ShardMap.Parse(Value(args, ref i)); break;
                case "--from": from = Value(args, ref i); break;
                case "--to": to = Value(args, ref i); break;
                case "--until": until = ParseState(Value(args, ref i)); break;
                case "--dry-run": dryRun = true; break;
                case "--copy-timeout": timeouts = timeouts with { Copy = Seconds(Value(args, ref i)) }; break;
                case "--ack-timeout": timeouts = timeouts with { Acknowledge = Seconds(Value(args, ref i)) }; break;
                case "--drain-timeout": timeouts = timeouts with { Drain = Seconds(Value(args, ref i)) }; break;
                case "--catch-up-timeout": timeouts = timeouts with { CatchUp = Seconds(Value(args, ref i)) }; break;
                default: throw new ArgumentException($"Unknown argument '{args[i]}'.");
            }
        }

        if (virtualShards is { Count: 0 })
        {
            throw new ArgumentException("--vshards names no virtual shard.");
        }

        return new ReshardRequest(args[0], virtualShards, from, to, until, dryRun, timeouts);
    }

    public static string Name(MoveState state) => state switch
    {
        MoveState.RolledBack => "rolled_back",
        _ => state.ToString().ToLowerInvariant(),
    };

    public static MoveState ParseState(string value) =>
        Enum.GetValues<MoveState>().FirstOrDefault(state => Name(state) == value, (MoveState)(-1)) is var state && state >= 0
            ? state
            : throw new ArgumentException($"'{value}' is not a move state.");

    private static string Value(IReadOnlyList<string> args, ref int i) =>
        ++i < args.Count ? args[i] : throw new ArgumentException($"{args[i - 1]} needs a value.");

    private static TimeSpan Seconds(string value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) && seconds > 0
            ? TimeSpan.FromSeconds(seconds)
            : throw new ArgumentException($"'{value}' is not a number of seconds.");
}

/// <summary>Runs <c>wallet-reshard</c> in a built (not started) Wallet.API host.</summary>
public static class ReshardHost
{
    /// <returns>The process exit code: 0 done, 1 refused or failed, 2 a usage error.</returns>
    public static async Task<int> RunReshardAsync(this IServiceProvider services, ReshardRequest request, TextWriter output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(output);
        if (services.GetService(typeof(ShardCatalog)) is not ShardCatalog catalog)
        {
            await output.WriteLineAsync("wallet-reshard needs the shard map catalog (Wallet:Sharding:Catalog:Enabled=true).").ConfigureAwait(false);
            return 2;
        }

        var scopes = (Microsoft.Extensions.DependencyInjection.IServiceScopeFactory)services.GetService(typeof(Microsoft.Extensions.DependencyInjection.IServiceScopeFactory))!;
        var runner = new ReshardRunner(
            (ShardMapSource)services.GetService(typeof(ShardMapSource))!, catalog, ReshardTables.From(scopes), output,
            (TimeProvider?)services.GetService(typeof(TimeProvider)) ?? TimeProvider.System);
        return await runner.RunAsync(request, cancellationToken).ConfigureAwait(false);
    }
}
