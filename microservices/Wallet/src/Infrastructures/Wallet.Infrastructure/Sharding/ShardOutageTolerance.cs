using Mehedi.EventBus;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Wallet.Application.Abstractions;
using Wallet.Application.Sharding;

namespace Wallet.Infrastructure.Sharding;

/// <summary>
/// How Wallet lives with one physical shard that cannot be reached (docs/design/11-postgres-sharding-plan.md, section
/// 8, "When a shard is down"): a transfer to a wallet on it is still accepted (<see cref="StandbyFallbackWalletDirectory"/>),
/// a consumed message for it waits instead of being dead-lettered (<see cref="ShardOutageRetryDispatcher"/>), and the
/// replica stays ready while another shard answers (<see cref="ShardsHealthCheck"/>, with every shard's state on
/// <c>/health/shards</c>).
/// </summary>
public static class ShardOutageTolerance
{
    /// <summary>
    /// Wraps the transfer's recipient lookup and the consumer's dispatcher, and adds the health check <c>shards</c>
    /// (tag <c>shards</c>, not <c>ready</c>). Call after the event bus and the shard sessions are registered.
    /// </summary>
    public static IServiceCollection AddShardOutageTolerance(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<ShardOutageRetryOptions>()
            .Bind(configuration.GetSection(ShardOutageRetryOptions.SectionName))
            .Validate(options => options.InitialBackoff > TimeSpan.Zero && options.MaxBackoff >= options.InitialBackoff,
                "Messaging:ShardOutage:InitialBackoff must be positive and MaxBackoff at least as long.")
            .ValidateOnStart();

        // The recipient lookup of a transfer: the sharded directory (whatever it needs), behind the standby fallback.
        services.Replace(ServiceDescriptor.Scoped<IWalletDirectory>(provider => new StandbyFallbackWalletDirectory(
            ActivatorUtilities.CreateInstance<ShardedWalletDirectory>(provider),
            provider.GetRequiredService<ShardSession>(),
            provider.GetRequiredService<IServiceScopeFactory>(),
            provider.GetRequiredService<ILogger<StandbyFallbackWalletDirectory>>())));

        // The consumer's dispatcher: the library's, retried in a fresh scope while the message's shard is unreachable.
        services.TryAddSingleton<MessageDispatcher>();
        services.Replace(ServiceDescriptor.Singleton<IMessageDispatcher>(provider => new ShardOutageRetryDispatcher(
            provider.GetRequiredService<MessageDispatcher>(),
            provider.GetRequiredService<IOptions<ShardOutageRetryOptions>>(),
            provider.GetService<TimeProvider>() ?? TimeProvider.System,
            provider.GetRequiredService<ILogger<ShardOutageRetryDispatcher>>())));

        services.AddHealthChecks().AddCheck<EveryShardHealthCheck>(EveryShardHealthCheck.Name, tags: [EveryShardHealthCheck.Tag]);
        return services;
    }
}

/// <summary>
/// The consumer's wait for an unreachable shard (<c>Messaging:ShardOutage</c>). Waits double from
/// <see cref="InitialBackoff"/> up to <see cref="MaxBackoff"/>, for as long as the shard is down.
/// </summary>
public sealed class ShardOutageRetryOptions
{
    public const string SectionName = "Messaging:ShardOutage";

    /// <summary>The first wait after a failure that says the shard cannot be reached (default 0.5 s).</summary>
    public TimeSpan InitialBackoff { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// The longest wait between two tries (default 5 s): also the most a message waits after the shard is back, so it
    /// stays short (one try is one login through PgBouncer, which fails at once while the shard is down).
    /// </summary>
    public TimeSpan MaxBackoff { get; set; } = TimeSpan.FromSeconds(5);
}

/// <summary>
/// Wallet.Worker's dispatcher (decorating the library's <see cref="MessageDispatcher"/>): a message that fails because
/// its shard cannot be reached (<see cref="ShardOutage.IsUnavailable"/>) or is still frozen for a move
/// (<see cref="ShardFrozenException"/>) is dispatched again, in a new scope, after a backoff, until the shard answers. It is never counted against <c>Messaging:Consumer:MaxAttempts</c> and never
/// dead-lettered for it: an outage is not the message's fault, and the same message succeeds once the shard is back
/// (the inbox makes the retry safe). Every other failure is the transport's as before: retried, then dead-lettered to
/// <c>wallet.dlq</c>.
/// </summary>
/// <remarks>
/// The partition waits meanwhile, and with it the messages behind this one, also those of the other shards: per-key
/// order is kept, and nothing is lost or paged for, at the price of Wallet's asynchronous work pausing until the shard
/// is back or its standby is promoted (<c>PostgresDown</c> fires after a minute; <c>ConsumerGroupStalled</c> after 15).
/// A wait past Kafka's <c>max.poll.interval.ms</c> (5 min) makes the replica rejoin its group; the message is then
/// handled again behind the inbox, without a duplicate.
/// </remarks>
public sealed partial class ShardOutageRetryDispatcher(
    IMessageDispatcher inner,
    IOptions<ShardOutageRetryOptions> options,
    TimeProvider time,
    ILogger<ShardOutageRetryDispatcher> logger) : IMessageDispatcher
{
    private readonly ShardOutageRetryOptions _options = options.Value;

    public async Task<DispatchOutcome> DispatchAsync(IncomingMessage message, string consumerName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var backoff = _options.InitialBackoff;
        var waited = TimeSpan.Zero;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var outcome = await inner.DispatchAsync(message, consumerName, cancellationToken).ConfigureAwait(false);
                if (attempt > 1)
                {
                    LogRecovered(logger, message.EventName, message.Position, attempt, waited.TotalSeconds);
                }

                return outcome;
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested && MustWait(exception))
            {
                LogShardUnavailable(logger, exception, message.EventName, message.Position, attempt, backoff.TotalMilliseconds);
            }

            await Task.Delay(backoff, time, cancellationToken).ConfigureAwait(false);
            waited += backoff;
            backoff = TimeSpan.FromTicks(Math.Min(backoff.Ticks * 2, _options.MaxBackoff.Ticks));
        }
    }

    // A virtual shard still being moved after Wallet:Sharding:Catalog:FrozenWait is waited for like an outage: the
    // move finishes or is rolled back, and the message is then good. The API keeps its own, shorter Retry-After.
    private static bool MustWait(Exception exception) =>
        exception is ShardFrozenException || ShardOutage.IsUnavailable(exception);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Handling {EventName} at {Position} failed: its shard cannot be reached or is being moved (try {Attempt}); waiting {DelayMs} ms, not dead-lettering")]
    private static partial void LogShardUnavailable(ILogger logger, Exception exception, string? eventName, string? position, int attempt, double delayMs);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Handled {EventName} at {Position} after its shard came back (try {Attempt}, {WaitedSeconds} s of waits)")]
    private static partial void LogRecovered(ILogger logger, string? eventName, string? position, int attempt, double waitedSeconds);
}

/// <summary>
/// A transfer's recipient when its shard's primary cannot be reached: read on that shard's standby instead, so the
/// sender's side still accepts the transfer (the hold, on the sender's shard). The recipient is only looked at in the
/// request anyway (is it there, is it active?); the credit leg on its own shard decides, once that shard is back, and
/// refuses the credit (refund, <c>recipient-unavailable</c>) if the wallet was suspended or closed meanwhile, exactly
/// as for a change after the request. Nothing here is a guess: a recipient the standby does not have (or no standby,
/// or the standby down too) keeps the outage, and the API answers <c>503</c>, never a false <c>404</c>.
/// </summary>
internal sealed partial class StandbyFallbackWalletDirectory(
    IWalletDirectory inner,
    ShardSession session,
    IServiceScopeFactory scopes,
    ILogger<StandbyFallbackWalletDirectory> logger) : IWalletDirectory
{
    public async Task<RemoteWallet?> FindAsync(Guid walletId, CancellationToken cancellationToken)
    {
        try
        {
            return await inner.FindAsync(walletId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception outage) when (!cancellationToken.IsCancellationRequested && ShardOutage.IsUnavailable(outage))
        {
            var found = await FindOnStandbyAsync(walletId, cancellationToken).ConfigureAwait(false);
            if (found is null)
            {
                throw;
            }

            LogReadOnStandby(logger, walletId);
            return found;
        }
    }

    private async Task<RemoteWallet?> FindOnStandbyAsync(Guid walletId, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var remote = scope.ServiceProvider.GetRequiredService<ShardSession>();
            remote.Route(ShardKey.ForId(walletId));
            if (remote.Current.Name == session.Current.Name || remote.Current.ReadConnectionString is null)
            {
                return null; // the request's own shard (its unit of work would fail anyway), or no standby to ask
            }

            // The standby; a miss there is asked of the primary (StandbyMissFallback), which fails again: no answer.
            var wallet = await scope.ServiceProvider.GetRequiredService<IWalletReadStore>()
                .GetWalletAsync(walletId, cancellationToken).ConfigureAwait(false);
            return wallet is null ? null : new RemoteWallet(wallet, IsLocal: false);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested && ShardOutage.IsUnavailable(exception))
        {
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "The primary of wallet {WalletId}'s shard cannot be reached; the transfer's recipient was read on its standby")]
    private static partial void LogReadOnStandby(ILogger logger, Guid walletId);
}
