using Mehedi.Core.SharedKernel;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Payout.Domain.Payouts;

namespace Payout.Application.UseCases.Payouts.Processing;

/// <summary>What one round of one claimed payout came to.</summary>
public enum PayoutAttemptOutcome
{
    /// <summary>The lease passed to another processor (or an answer arrived) before anything was done.</summary>
    LeaseLost,

    /// <summary>The payout was not due (or final) after all; nothing was done.</summary>
    NotDue,

    /// <summary>An attempt started: its request to the bank is in the outbox, and its answer awaited.</summary>
    Requested,

    /// <summary>No answer by the deadline: the outcome is unknown (a timeout); asked again after the backoff.</summary>
    TimedOut,

    /// <summary>Out of attempts with every answer definitive: failed (<c>attempts-exhausted</c>).</summary>
    Failed,

    /// <summary>The round broke off with an unexpected error; the payout is taken again when its lease ends.</summary>
    Error,
}

/// <summary>
/// Moves one claimed payout on: loads it, asks the aggregate (<see cref="Domain.Payouts.Payout.Advance"/>), releases the
/// lease, saves, logs. The bank is reached only through Kafka, so nothing here waits for it: the aggregate either starts
/// an attempt (counted, outcome unknown, the request to the bank staged in the outbox with the same save, the answer
/// awaited until <c>BankTimeout</c> from now), or, if the deadline of the attempt before has passed without an answer,
/// records the timeout (outcome unknown) and makes it due again after the backoff. The answers themselves are recorded
/// by <c>RecordBankAnswerCommand</c>, from <c>partners.bank-payment-results</c>.
/// </summary>
/// <remarks>
/// <para>Run it in a scope of its own per payout. A save that finds the lease taken by another processor, or the payout
/// changed by an answer, throws <c>ConcurrencyConflictException</c> (the database's concurrency check) and changes
/// nothing.</para>
/// <para>An unknown outcome never fails the payout: it is asked again with the same key until the bank answers
/// definitively, past <c>MaxAttempts</c> if need be (<c>Payout.Advance</c>). The request and the attempt commit
/// together, so there is no window in which the bank was asked and Payout does not know it.</para>
/// </remarks>
public sealed partial class PayoutAttemptRunner(
    IPayoutClaimStore claims,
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

        var advance = payout.Advance(
            timeProvider.GetUtcNow().UtcDateTime, _options.RetryPolicy(), _options.BankTimeout, jitter.NextSample());

        // Whatever happened, the round is over: the lease ends with the save (the attempt, its deadline and the request
        // to the bank in the outbox commit together).
        claims.Release(payout);
        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        switch (advance)
        {
            case PayoutAdvance.NotDue:
                return PayoutAttemptOutcome.NotDue;
            case PayoutAdvance.TimedOut:
                LogTimedOut(logger, payout.Id, payout.Attempts, payout.NextAttemptAt);
                return PayoutAttemptOutcome.TimedOut;
            case PayoutAdvance.Failed:
                // Out of attempts, and every earlier answer was definitive (Payout:Processor:MaxAttempts was lowered).
                LogFailed(logger, payout.Id, payout.WithdrawalId, payout.Attempts, payout.FailureReason, payout.LastError);
                return PayoutAttemptOutcome.Failed;
            case PayoutAdvance.RequestedToResolve:
                LogResolving(logger, payout.Id, payout.Attempts, payout.LastError);
                LogRequested(logger, payout.Id, payout.Attempts, payout.AnswerDueAt);
                return PayoutAttemptOutcome.Requested;
            default:
                LogRequested(logger, payout.Id, payout.Attempts, payout.AnswerDueAt);
                return PayoutAttemptOutcome.Requested;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Payout {PayoutId}: lease lost to another processor, skipped")]
    private static partial void LogLeaseLost(ILogger logger, Guid payoutId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Payout {PayoutId}: attempt {Attempts} sent to the bank; answer awaited until {AnswerDueAt:O}")]
    private static partial void LogRequested(ILogger logger, Guid payoutId, int attempts, DateTime? answerDueAt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Payout {PayoutId}: no answer to attempt {Attempts} in time; outcome unknown, asking again with the same key at {NextAttemptAt:O}")]
    private static partial void LogTimedOut(ILogger logger, Guid payoutId, int attempts, DateTime? nextAttemptAt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Payout {PayoutId} for withdrawal {WithdrawalId} failed after {Attempts} attempt(s): {Reason} (last error {LastError})")]
    private static partial void LogFailed(ILogger logger, Guid payoutId, Guid withdrawalId, int attempts, string? reason, string? lastError);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Payout {PayoutId}: attempts used up but the last outcome was unknown; attempt {Attempts} asks the bank again with the same key (last error {LastError})")]
    private static partial void LogResolving(ILogger logger, Guid payoutId, int attempts, string? lastError);
}
