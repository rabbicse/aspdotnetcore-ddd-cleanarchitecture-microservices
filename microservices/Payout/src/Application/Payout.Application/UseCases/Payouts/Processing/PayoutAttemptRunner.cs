using Mehedi.Core.SharedKernel;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Payout.Application.Abstractions.Bank;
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
/// Moves one claimed payout on. The bank is reached only through Kafka, so nothing here waits for it: a due payout
/// either starts an attempt (counted, outcome unknown, the request to the bank staged in the outbox with the same
/// save, the answer awaited until <c>BankTimeout</c> from now), or, if the deadline of the attempt before has passed
/// without an answer, records the timeout (outcome unknown) and becomes due again after the backoff. The answers
/// themselves are recorded by <c>RecordBankAnswerCommand</c>, from <c>partners.bank-payment-results</c>.
/// </summary>
/// <remarks>
/// <para>Run it in a scope of its own per payout. A save that finds the lease taken by another processor, or ended by
/// an answer, throws (the database's concurrency check) and changes nothing.</para>
/// <para>An unknown outcome never fails the payout: it is asked again with the same key until the bank answers
/// definitively, past <c>MaxAttempts</c> if need be (<c>Payout.BeginAttempt</c>). The request and the attempt commit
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

        var policy = _options.RetryPolicy();
        var now = timeProvider.GetUtcNow().UtcDateTime;
        if (!payout.IsDue(now))
        {
            claims.Release(payout);
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return PayoutAttemptOutcome.NotDue;
        }

        if (payout.IsAwaitingAnswer)
        {
            // The deadline passed without an answer: the bank may have paid. Ask again later with the same key.
            payout.RecordUnknownOutcome(BankErrorCodes.Timeout, now, policy, jitter.NextSample());
            claims.Release(payout);
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            LogTimedOut(logger, payout.Id, payout.Attempts, payout.NextAttemptAt);
            return PayoutAttemptOutcome.TimedOut;
        }

        if (payout.OutcomeUnknown && payout.Attempts >= policy.MaxAttempts)
        {
            LogResolving(logger, payout.Id, payout.Attempts, payout.LastError);
        }

        if (!payout.BeginAttempt(now, policy, _options.BankTimeout))
        {
            // Out of attempts, and every earlier answer was definitive (Payout:Processor:MaxAttempts was lowered).
            claims.Release(payout);
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            LogFailed(logger, payout.Id, payout.WithdrawalId, payout.Attempts, payout.FailureReason, payout.LastError);
            return PayoutAttemptOutcome.Failed;
        }

        // The attempt, its deadline and the request to the bank (outbox) commit together.
        claims.Release(payout);
        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        LogRequested(logger, payout.Id, payout.Attempts, payout.AnswerDueAt);
        return PayoutAttemptOutcome.Requested;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Payout {PayoutId}: lease lost to another processor, skipped")]
    private static partial void LogLeaseLost(ILogger logger, Guid payoutId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Payout {PayoutId}: attempt {Attempts} sent to the bank; answer awaited until {AnswerDueAt:O}")]
    private static partial void LogRequested(ILogger logger, Guid payoutId, int attempts, DateTime? answerDueAt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Payout {PayoutId}: no answer to attempt {Attempts} in time; outcome unknown, asking again with the same key at {NextAttemptAt:O}")]
    private static partial void LogTimedOut(ILogger logger, Guid payoutId, int attempts, DateTime? nextAttemptAt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Payout {PayoutId} for withdrawal {WithdrawalId} failed after {Attempts} attempt(s): {Reason} (last error {LastError})")]
    private static partial void LogFailed(ILogger logger, Guid payoutId, Guid withdrawalId, int attempts, string? reason, string? lastError);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Payout {PayoutId}: attempts used up ({Attempts}) but the last outcome is unknown ({LastError}); asking the bank again with the same key")]
    private static partial void LogResolving(ILogger logger, Guid payoutId, int attempts, string? lastError);
}
