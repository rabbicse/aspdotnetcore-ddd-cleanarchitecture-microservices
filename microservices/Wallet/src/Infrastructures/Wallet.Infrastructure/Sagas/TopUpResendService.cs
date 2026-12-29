using Mehedi.Application.SharedKernel.Enums;
using Mehedi.Mediator;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Wallet.Application.Sagas;
using Wallet.Application.Sharding;
using Wallet.Application.UseCases.TopUps.Commands;
using Wallet.Domain.TopUps;
using Wallet.Infrastructure.Sharding;

namespace Wallet.Infrastructure.Sagas;

/// <summary>
/// Wallet.Worker's top-up re-ask: every <c>Sagas:TopUpResendSweep:Interval</c> it finds the top-ups still pending
/// <c>Sagas:TopUpResendAfter</c> after their charge was last asked for (fewer than <c>Sagas:TopUpMaxResends</c> times
/// again) and asks again (<see cref="ResendCardChargeCommand"/>: <c>wallet.card-charge-requested.v1</c> with a new event
/// id, the same top-up id and amount), each in a scope of its own. The card gateway is idempotent on the top-up id, so a
/// charge that already happened is answered again, not charged twice. Any number of worker replicas can sweep side by
/// side: <c>top_ups.version</c> lets one repeat of a top-up commit; the others get a conflict and find it not due on the
/// next sweep.
/// </summary>
/// <remarks>Never fails a top-up (see <see cref="SagaOptions"/>): a top-up still unanswered after the last repeat stays
/// pending and is alerted on (<c>TopUpsStuckPending</c>).</remarks>
public sealed partial class TopUpResendService(
    IServiceScopeFactory scopes,
    IOptions<SagaOptions> options,
    TimeProvider timeProvider,
    ILogger<TopUpResendService> logger) : BackgroundService
{
    private readonly SagaOptions _options = options.Value;

    /// <summary>One sweep, shard by shard: asks again for up to <c>BatchSize</c> top-ups' charges per physical shard; returns how many were asked for again.</summary>
    public async Task<int> SweepAsync(CancellationToken cancellationToken)
    {
        var resent = 0;
        foreach (var shard in scopes.Shards())
        {
            resent += await SweepAsync(shard, cancellationToken).ConfigureAwait(false);
        }

        return resent;
    }

    // One physical shard's due top-ups, each asked for again in a scope of its own on the shard.
    private async Task<int> SweepAsync(PhysicalShard shard, CancellationToken cancellationToken)
    {
        IReadOnlyList<Guid> due;
        await using (var scope = scopes.CreateShardScope(shard))
        {
            var topUps = scope.ServiceProvider.GetRequiredService<ITopUpRepository>();
            var cutoff = timeProvider.GetUtcNow().UtcDateTime - _options.TopUpResendAfter;
            due = await topUps
                .FindChargeRequestsDueAsync(cutoff, _options.TopUpMaxResends, _options.TopUpResendSweep.BatchSize, cancellationToken)
                .ConfigureAwait(false);
        }

        var resent = 0;
        foreach (var topUpId in due)
        {
            try
            {
                await using var scope = scopes.CreateShardScope(shard);
                var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
                var result = await mediator.Send(new ResendCardChargeCommand(topUpId), cancellationToken).ConfigureAwait(false);
                if (result.Status == ResultStatus.Ok && result.Value == ChargeResendOutcome.Sent)
                {
                    resent++;
                }
                else if (result.Status != ResultStatus.Ok)
                {
                    // A conflict (the gateway's answer, or another replica, committed at the same moment) is settled on the next sweep.
                    LogNotResent(logger, topUpId, result.Status);
                }
            }
            catch (Exception exception) when (exception is ShardFrozenException or ShardRoutingException)
            {
                // Its virtual shard is being moved, or has just moved (S3): nothing was saved; the next sweep, on the
                // shard that then holds it, picks it up.
            }
        }

        return resent;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LogStarted(logger, _options.TopUpResendAfter, _options.TopUpMaxResends, _options.TopUpResendSweep.Interval);
        while (!stoppingToken.IsCancellationRequested)
        {
            var full = false;
            try
            {
                full = await SweepAsync(stoppingToken).ConfigureAwait(false) >= _options.TopUpResendSweep.BatchSize;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
#pragma warning disable CA1031 // The loop must survive a failed sweep (the database restarting, say).
            catch (Exception exception)
#pragma warning restore CA1031
            {
                LogSweepFailed(logger, exception);
            }

            if (full)
            {
                continue;
            }

            try
            {
                await Task.Delay(_options.TopUpResendSweep.Interval, timeProvider, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Top-up re-ask sweep started: a charge unanswered for {ResendAfter} is asked for again, at most {MaxResends} times, every {Interval}")]
    private static partial void LogStarted(ILogger logger, TimeSpan resendAfter, int maxResends, TimeSpan interval);

    [LoggerMessage(Level = LogLevel.Information, Message = "Top-up {TopUpId} not asked for again this sweep ({Status}); tried again on the next")]
    private static partial void LogNotResent(ILogger logger, Guid topUpId, ResultStatus status);

    [LoggerMessage(Level = LogLevel.Error, Message = "Top-up re-ask sweep failed; trying again after the interval")]
    private static partial void LogSweepFailed(ILogger logger, Exception exception);
}
