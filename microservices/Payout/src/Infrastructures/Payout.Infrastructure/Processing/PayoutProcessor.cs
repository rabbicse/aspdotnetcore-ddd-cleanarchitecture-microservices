using System.Diagnostics;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Payout.Application.UseCases.Payouts.Processing;
using Payout.Domain.SeedWork;

namespace Payout.Infrastructure.Processing;

/// <summary>
/// Payout.Worker's durable payout processor: claims due payouts from PostgreSQL (<see cref="IPayoutClaimStore"/>,
/// <c>FOR UPDATE SKIP LOCKED</c> under a lease) and moves each on (<see cref="PayoutAttemptRunner"/>: a new attempt,
/// whose request to the bank leaves through the outbox, or a timeout recorded for an attempt left unanswered),
/// concurrently, each in a scope of its own. Any number of workers can run it side by side.
/// </summary>
/// <remarks>
/// Nothing is kept in memory between rounds: a payout's next attempt time and attempt count live in its row, so a
/// restart (or a crash, once the lease ends) loses nothing. Idle, it polls every <c>PollInterval</c>; there is no
/// LISTEN/NOTIFY, which PgBouncer in transaction mode would not carry.
/// </remarks>
public sealed partial class PayoutProcessor : BackgroundService
{
    /// <summary>
    /// The span of one attempt (<c>payout attempt</c>): its own trace, since the claim runs outside any request, so the
    /// attempt's database commands and the outbox row of its bank request show up in Jaeger as one unit. Source name: Observability's
    /// <c>ActivitySourceName</c> ("Payout").
    /// </summary>
    internal static readonly ActivitySource ActivitySource = new(Observability.ObservabilityExtensions.ActivitySourceName);

    private readonly IServiceScopeFactory _scopes;
    private readonly PayoutProcessingOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PayoutProcessor> _logger;

    public PayoutProcessor(
        IServiceScopeFactory scopes,
        IOptions<PayoutProcessingOptions> options,
        TimeProvider timeProvider,
        ILogger<PayoutProcessor> logger)
        : this(scopes, options, timeProvider, logger, DefaultProcessorId())
    {
    }

    /// <summary>For tests: a processor with a known id.</summary>
    public PayoutProcessor(
        IServiceScopeFactory scopes,
        IOptions<PayoutProcessingOptions> options,
        TimeProvider timeProvider,
        ILogger<PayoutProcessor> logger,
        string processorId)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(processorId);
        _scopes = scopes;
        _options = options.Value;
        _timeProvider = timeProvider;
        _logger = logger;
        ProcessorId = processorId;
    }

    /// <summary>Written to <c>locked_by</c> of the payouts it claims.</summary>
    public string ProcessorId { get; }

    /// <summary>One round: claims up to <c>BatchSize</c> due payouts and makes one attempt of each.</summary>
    /// <returns>The outcome per claimed payout.</returns>
    public async Task<IReadOnlyList<PayoutAttemptOutcome>> ProcessDueAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<PayoutClaim> claims;
        await using (var scope = _scopes.CreateAsyncScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IPayoutClaimStore>();
            claims = await store.ClaimDueAsync(
                ProcessorId, _options.BatchSize, _options.Lease, _timeProvider.GetUtcNow().UtcDateTime, cancellationToken)
                .ConfigureAwait(false);
        }

        if (claims.Count == 0)
        {
            return [];
        }

        return await Task.WhenAll(claims.Select(claim => RunAsync(claim, cancellationToken))).ConfigureAwait(false);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LogStarted(_logger, ProcessorId, _options.BatchSize, _options.MaxAttempts);

        while (!stoppingToken.IsCancellationRequested)
        {
            var claimed = 0;
            try
            {
                claimed = (await ProcessDueAsync(stoppingToken).ConfigureAwait(false)).Count;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
#pragma warning disable CA1031 // The loop must survive a failed round (the database restarting, say).
            catch (Exception exception)
#pragma warning restore CA1031
            {
                LogRoundFailed(_logger, exception);
            }

            // A full batch suggests more are due: go again at once. Otherwise wait.
            if (claimed < _options.BatchSize)
            {
                try
                {
                    await Task.Delay(_options.PollInterval, _timeProvider, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private async Task<PayoutAttemptOutcome> RunAsync(PayoutClaim claim, CancellationToken cancellationToken)
    {
        using var activity = ActivitySource.StartActivity("payout attempt", ActivityKind.Internal);
        activity?.SetTag("payout.id", claim.PayoutId.ToString());
        activity?.SetTag("payout.processor.id", ProcessorId);

        var outcome = await AttemptAsync(claim, cancellationToken).ConfigureAwait(false);
        activity?.SetTag("payout.attempt.outcome", outcome.ToString());
        if (outcome == PayoutAttemptOutcome.Error)
        {
            activity?.SetStatus(ActivityStatusCode.Error);
        }

        return outcome;
    }

    private async Task<PayoutAttemptOutcome> AttemptAsync(PayoutClaim claim, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            var runner = scope.ServiceProvider.GetRequiredService<PayoutAttemptRunner>();
            return await runner.RunAsync(claim, cancellationToken).ConfigureAwait(false);
        }
        catch (ConcurrencyConflictException)
        {
            // The lease ended and another processor claimed the payout, or a bank answer changed it (and ended the lease)
            // first: this round's change is dropped; the other side's stands.
            LogLeaseLost(_logger, claim.PayoutId);
            return PayoutAttemptOutcome.LeaseLost;
        }
        catch (DbUpdateException exception)
        {
            if (await LeaseLostAsync(claim).ConfigureAwait(false))
            {
                // The same, found by another constraint first (the stable id of an event the other side already staged).
                // Nothing of this save was kept.
                LogLeaseLost(_logger, claim.PayoutId);
                return PayoutAttemptOutcome.LeaseLost;
            }

            LogAttemptFailed(_logger, exception, claim.PayoutId);
            return PayoutAttemptOutcome.Error;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // One payout's failure must not stop the others; its lease ends and it is retried.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            LogAttemptFailed(_logger, exception, claim.PayoutId);
            return PayoutAttemptOutcome.Error;
        }
    }

    private async Task<bool> LeaseLostAsync(PayoutClaim claim)
    {
        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<IPayoutClaimStore>();
            return await store.LoadClaimedAsync(claim, CancellationToken.None).ConfigureAwait(false) is null;
        }
#pragma warning disable CA1031 // Only a check: if it fails, the original error is reported.
        catch (Exception)
#pragma warning restore CA1031
        {
            return false;
        }
    }

    private static string DefaultProcessorId() => string.Create(
        CultureInfo.InvariantCulture,
        $"{Environment.MachineName}-{Environment.ProcessId}-{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..8]}");

    [LoggerMessage(Level = LogLevel.Information, Message = "Payout processor {ProcessorId} started: batches of {BatchSize}, up to {MaxAttempts} attempts")]
    private static partial void LogStarted(ILogger logger, string processorId, int batchSize, int maxAttempts);

    [LoggerMessage(Level = LogLevel.Error, Message = "Payout processor round failed; trying again after the poll interval")]
    private static partial void LogRoundFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Payout {PayoutId}: lease lost while saving; another processor has it")]
    private static partial void LogLeaseLost(ILogger logger, Guid payoutId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Payout {PayoutId}: attempt failed unexpectedly; retried when its lease ends")]
    private static partial void LogAttemptFailed(ILogger logger, Exception exception, Guid payoutId);
}
