using Mehedi.Application.SharedKernel.Enums;
using Mehedi.Mediator;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Wallet.Application.Sagas;
using Wallet.Application.Sharding;
using Wallet.Application.UseCases.Transfers.Commands;
using Wallet.Domain.Transfers;
using Wallet.Infrastructure.Sharding;

namespace Wallet.Infrastructure.Sagas;

/// <summary>
/// Wallet.Worker's transfer timeout: every <c>Sagas:TimeoutSweep:Interval</c> it finds the transfers still waiting for
/// Screening after <c>Sagas:TransferTimeout</c> and rejects each (<see cref="ExpireTransferCommand"/>, reason
/// <c>screening-timeout</c>, hold released), each in a scope of its own. Any number of worker replicas can sweep side by
/// side: <c>wallets.version</c> lets one change of a transfer commit; the others find it finished and do nothing.
/// </summary>
/// <remarks>Only transfers time out; withdrawals and top-ups never do (see <see cref="SagaOptions"/>).</remarks>
public sealed partial class TransferTimeoutService(
    IServiceScopeFactory scopes,
    IOptions<SagaOptions> options,
    TimeProvider timeProvider,
    ILogger<TransferTimeoutService> logger) : BackgroundService
{
    private readonly SagaOptions _options = options.Value;

    /// <summary>
    /// One sweep, shard by shard: rejects up to <c>BatchSize</c> timed-out transfers per physical shard; returns how many
    /// were rejected.
    /// </summary>
    public async Task<int> SweepAsync(CancellationToken cancellationToken)
    {
        var expired = 0;
        foreach (var shard in scopes.Shards())
        {
            expired += await SweepAsync(shard, cancellationToken).ConfigureAwait(false);
        }

        return expired;
    }

    private async Task<int> SweepAsync(PhysicalShard shard, CancellationToken cancellationToken)
    {
        IReadOnlyList<Guid> due;
        await using (var scope = scopes.CreateShardScope(shard))
        {
            var transfers = scope.ServiceProvider.GetRequiredService<ITransferRepository>();
            var cutoff = timeProvider.GetUtcNow().UtcDateTime - _options.TransferTimeout;
            due = await transfers.FindWaitingSinceAsync(cutoff, _options.TimeoutSweep.BatchSize, cancellationToken)
                .ConfigureAwait(false);
        }

        var expired = 0;
        foreach (var transferId in due)
        {
            try
            {
                await using var scope = scopes.CreateShardScope(shard);
                var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
                var result = await mediator.Send(new ExpireTransferCommand(transferId), cancellationToken).ConfigureAwait(false);
                if (result.Status == ResultStatus.Ok)
                {
                    expired++;
                }
                else
                {
                    // A conflict (a screening result committed at the same moment) is settled on the next sweep.
                    LogNotExpired(logger, transferId, result.Status);
                }
            }
            catch (Exception exception) when (exception is ShardFrozenException or ShardRoutingException)
            {
                // Its virtual shard is being moved, or has just moved (S3): nothing was saved; the next sweep, on the
                // shard that then holds it, picks it up.
            }
        }

        return expired;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LogStarted(logger, _options.TransferTimeout, _options.TimeoutSweep.Interval);
        while (!stoppingToken.IsCancellationRequested)
        {
            var full = false;
            try
            {
                full = await SweepAsync(stoppingToken).ConfigureAwait(false) >= _options.TimeoutSweep.BatchSize;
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
                await Task.Delay(_options.TimeoutSweep.Interval, timeProvider, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Transfer timeout sweep started: transfers waiting for Screening longer than {Timeout} are rejected, every {Interval}")]
    private static partial void LogStarted(ILogger logger, TimeSpan timeout, TimeSpan interval);

    [LoggerMessage(Level = LogLevel.Information, Message = "Transfer {TransferId} not expired this sweep ({Status}); tried again on the next")]
    private static partial void LogNotExpired(ILogger logger, Guid transferId, ResultStatus status);

    [LoggerMessage(Level = LogLevel.Error, Message = "Transfer timeout sweep failed; trying again after the interval")]
    private static partial void LogSweepFailed(ILogger logger, Exception exception);
}
