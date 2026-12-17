using Mehedi.Core.SharedKernel;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Payout.Application.Abstractions.Bank;
using Payout.Domain.Payouts;
using PayoutAggregate = Payout.Domain.Payouts.Payout;

namespace Payout.Application.UseCases.Payouts.Processing;

/// <summary>What one attempt came to.</summary>
public enum PayoutAttemptOutcome
{
    /// <summary>The lease passed to another processor before anything was done.</summary>
    LeaseLost,

    /// <summary>The payout was not due (or final) after all; nothing was done.</summary>
    NotDue,

    Succeeded,

    /// <summary>Failed for good: declined, or out of attempts.</summary>
    Failed,

    /// <summary>A transient failure; the payout is due again later.</summary>
    RetryScheduled,

    /// <summary>The attempt broke off with an unexpected error; the payout is tried again when its lease ends.</summary>
    Error,
}

/// <summary>
/// Makes one attempt of one claimed payout: counts the attempt and marks its outcome unknown (saved before the bank is
/// called), calls the bank with the payout id as idempotency key and a timeout, then records the outcome. The status
/// change and its integration event (<c>payout.succeeded.v1</c> / <c>payout.failed.v1</c>) are saved together,
/// through the outbox.
/// </summary>
/// <remarks>
/// <para>Run it in a scope of its own per payout. A save that finds the lease taken by another processor throws (the
/// database's concurrency check); the other processor repeats the call, which the bank's idempotency makes safe.</para>
/// <para>Three kinds of answer: definitive (accepted, declined, or a 503 "not processed"), recorded as such; and
/// unknown (a timeout, an unexpected exception), after which the bank may have paid. An unknown outcome never fails the
/// payout: it is retried with the same key until the bank answers definitively (<c>Payout.RecordUnknownOutcome</c>).
/// A crash between the call and the save leaves the outcome unknown in the row, so the next attempt asks again too.</para>
/// </remarks>
public sealed partial class PayoutAttemptRunner(
    IPayoutClaimStore claims,
    IBankClient bank,
    IUnitOfWork unitOfWork,
    JitterSource jitter,
    TimeProvider timeProvider,
    IOptions<PayoutProcessingOptions> options,
    ILogger<PayoutAttemptRunner> logger)
{
    private readonly PayoutProcessingOptions _options = options.Value;

    public async Task<PayoutAttemptOutcome> RunAsync(PayoutClaim claim, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(claim);

        var payout = await claims.LoadClaimedAsync(claim, cancellationToken).ConfigureAwait(false);
        if (payout is null)
        {
            LogLeaseLost(logger, claim.PayoutId);
            return PayoutAttemptOutcome.LeaseLost;
        }

        var policy = _options.RetryPolicy();
        var now = Now();
        if (!payout.IsDue(now))
        {
            claims.Release(payout);
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return PayoutAttemptOutcome.NotDue;
        }

        if (payout.OutcomeUnknown && payout.Attempts >= policy.MaxAttempts)
        {
            LogResolving(logger, payout.Id, payout.Attempts, payout.LastError);
        }

        if (!payout.BeginAttempt(now, policy))
        {
            // Out of attempts, and every earlier answer was definitive (Payout:Processor:MaxAttempts was lowered).
            claims.Release(payout);
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            LogFailed(logger, payout.Id, payout.WithdrawalId, payout.Attempts, payout.FailureReason, payout.LastError);
            return PayoutAttemptOutcome.Failed;
        }

        // Counted, and its outcome marked unknown, before the call: an attempt cut short by a crash still counts, and
        // the next attempt asks the bank again instead of giving up on money that may have left.
        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        var (response, unknown) = await CallBankAsync(payout, cancellationToken).ConfigureAwait(false);
        now = Now();

        PayoutAttemptOutcome outcome;
        switch (response?.Outcome)
        {
            case null:
                // No answer: the bank may have paid. Ask again with the same key; never fail on this.
                payout.RecordUnknownOutcome(unknown!, now, policy, jitter.NextSample());
                outcome = PayoutAttemptOutcome.RetryScheduled;
                break;
            case BankOutcome.Accepted:
                payout.Succeed(response.BankReference!, now);
                outcome = PayoutAttemptOutcome.Succeeded;
                break;
            case BankOutcome.Declined:
                payout.Decline(response.Code ?? BankErrorCodes.AccountClosed, now);
                outcome = PayoutAttemptOutcome.Failed;
                break;
            default:
                payout.FailTransiently(response.Code ?? BankErrorCodes.Unavailable, now, policy, jitter.NextSample());
                outcome = payout.Status == PayoutStatus.Failed ? PayoutAttemptOutcome.Failed : PayoutAttemptOutcome.RetryScheduled;
                break;
        }

        claims.Release(payout);

        // The bank has answered: record it even if the host is stopping.
        await unitOfWork.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);

        switch (outcome)
        {
            case PayoutAttemptOutcome.Succeeded:
                LogSucceeded(logger, payout.Id, payout.WithdrawalId, payout.Attempts);
                break;
            case PayoutAttemptOutcome.Failed:
                LogFailed(logger, payout.Id, payout.WithdrawalId, payout.Attempts, payout.FailureReason, payout.LastError);
                break;
            default:
                LogRetry(logger, payout.Id, payout.Attempts, payout.LastError, payout.NextAttemptAt);
                break;
        }

        return outcome;
    }

    /// <summary>
    /// The bank's answer, or none (<see langword="null"/>) with the reason the outcome is unknown: <c>timeout</c> (no
    /// answer within <c>BankTimeout</c>) or <c>error</c> (an unexpected exception). Stopping the host propagates.
    /// </summary>
    private async Task<(BankPayoutResponse? Response, string? Unknown)> CallBankAsync(
        PayoutAggregate payout, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(_options.BankTimeout, timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        var request = new BankPayoutRequest(payout.Id, payout.Amount, payout.Currency, payout.BeneficiaryRef);

        try
        {
            return (await bank.PayAsync(request, linked.Token).ConfigureAwait(false), null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, BankErrorCodes.Timeout);
        }
        catch (TimeoutException)
        {
            return (null, BankErrorCodes.Timeout);
        }
#pragma warning disable CA1031 // Any failure of the partner call leaves the attempt's outcome unknown.
        catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
        {
            LogBankError(logger, exception, payout.Id);
            return (null, BankErrorCodes.Error);
        }
    }

    private DateTime Now() => timeProvider.GetUtcNow().UtcDateTime;

    [LoggerMessage(Level = LogLevel.Information, Message = "Payout {PayoutId}: lease lost to another processor, skipped")]
    private static partial void LogLeaseLost(ILogger logger, Guid payoutId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Payout {PayoutId} for withdrawal {WithdrawalId} succeeded after {Attempts} attempt(s)")]
    private static partial void LogSucceeded(ILogger logger, Guid payoutId, Guid withdrawalId, int attempts);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Payout {PayoutId} for withdrawal {WithdrawalId} failed after {Attempts} attempt(s): {Reason} (last error {LastError})")]
    private static partial void LogFailed(ILogger logger, Guid payoutId, Guid withdrawalId, int attempts, string? reason, string? lastError);

    [LoggerMessage(Level = LogLevel.Information, Message = "Payout {PayoutId}: attempt {Attempts} failed ({Error}); next attempt at {NextAttemptAt:O}")]
    private static partial void LogRetry(ILogger logger, Guid payoutId, int attempts, string? error, DateTime? nextAttemptAt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Payout {PayoutId}: attempts used up ({Attempts}) but the last outcome is unknown ({LastError}); asking the bank again with the same key")]
    private static partial void LogResolving(ILogger logger, Guid payoutId, int attempts, string? lastError);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Payout {PayoutId}: the bank call failed unexpectedly")]
    private static partial void LogBankError(ILogger logger, Exception exception, Guid payoutId);
}
