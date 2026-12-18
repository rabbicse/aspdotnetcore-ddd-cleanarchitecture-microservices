using Mehedi.Core.SharedKernel;
using Mehedi.Mediator;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Payout.Application.Abstractions.Bank;
using Payout.Application.UseCases.Payouts.Processing;
using Payout.Domain.Payouts;
using PayoutAggregate = Payout.Domain.Payouts.Payout;

namespace Payout.Application.UseCases.Payouts.Answers;

/// <summary>
/// Records the bank's answer to an attempt (an event on <c>partners.bank-payment-results</c>).
/// </summary>
/// <param name="PayoutId">The payout, the bank's idempotency key.</param>
/// <param name="Attempt">The attempt the answer is about (for accepted and declined: the one it was first given for).</param>
/// <param name="Outcome">What the bank said.</param>
/// <param name="Detail">The bank's reference when accepted; its code otherwise (<c>account-closed</c>, <c>unavailable</c>).</param>
public sealed record RecordBankAnswerCommand(Guid PayoutId, int Attempt, BankOutcome Outcome, string Detail)
    : IRequest<BankAnswerResult>;

/// <summary>What became of an answer.</summary>
public enum BankAnswerResult
{
    /// <summary>The payout changed: succeeded, failed, or due again after the backoff (a 503).</summary>
    Applied,

    /// <summary>Nothing changed: the payout is final already, or a 503 was about an older attempt.</summary>
    Ignored,

    /// <summary>No payout has the id; the answer is ignored.</summary>
    UnknownPayout,
}

/// <summary>
/// Applies the bank's answer to its payout. Accepted and declined are definitive for the idempotency key, so they
/// finish a pending payout whatever attempt they name (an answer re-sent for a later attempt, or one that arrives after
/// the processor gave up waiting); a 503 counts only for the latest attempt whose outcome is still unknown. An answer
/// for a final payout changes nothing (logged; a contradicting one with a warning). An answer for an unknown payout is
/// logged and ignored, not dead-lettered: Partners only answers what Payout asked, so it is a foreign or very old
/// message, and retrying it would never help.
/// </summary>
/// <remarks>
/// The change ends any lease a processor holds on the payout and replaces its concurrency token
/// (<see cref="IPayoutClaimStore.Fence"/>). So a processor that claimed the payout before the answer arrived fails its
/// own save (lease lost) and cannot overwrite the answer; if a processor claims it, or another answer changes it,
/// between this handler's read and its save, this save fails instead and the consumer retries it (and then finds the
/// payout final, or the answer stale).
/// </remarks>
public sealed partial class RecordBankAnswerCommandHandler(
    IPayoutRepository payouts,
    IPayoutClaimStore claims,
    IUnitOfWork unitOfWork,
    JitterSource jitter,
    TimeProvider timeProvider,
    IOptions<PayoutProcessingOptions> options,
    ILogger<RecordBankAnswerCommandHandler> logger) : IRequestHandler<RecordBankAnswerCommand, BankAnswerResult>
{
    public async Task<BankAnswerResult> Handle(RecordBankAnswerCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var payout = await payouts.GetAsync(request.PayoutId, cancellationToken).ConfigureAwait(false);
        if (payout is null)
        {
            LogUnknownPayout(logger, request.PayoutId, request.Outcome);
            return BankAnswerResult.UnknownPayout;
        }

        if (payout.IsFinal)
        {
            if (Agrees(payout, request.Outcome))
            {
                LogAlreadyFinal(logger, payout.Id, payout.Status, request.Outcome);
            }
            else
            {
                LogContradicting(logger, payout.Id, payout.Status, request.Outcome, request.Attempt);
            }

            return BankAnswerResult.Ignored;
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        switch (request.Outcome)
        {
            case BankOutcome.Accepted:
                payout.Succeed(request.Detail, now);
                break;
            case BankOutcome.Declined:
                payout.Decline(request.Detail, now);
                break;
            default:
                if (!payout.ApplyUnavailable(request.Attempt, request.Detail, now, options.Value.RetryPolicy(), jitter.NextSample()))
                {
                    LogStale(logger, payout.Id, request.Attempt, payout.Attempts);
                    return BankAnswerResult.Ignored;
                }

                break;
        }

        claims.Fence(payout);
        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        LogApplied(logger, payout.Id, payout.WithdrawalId, request.Outcome, request.Attempt, payout.Status);
        return BankAnswerResult.Applied;
    }

    private static bool Agrees(PayoutAggregate payout, BankOutcome outcome) => outcome switch
    {
        BankOutcome.Accepted => payout.Status == PayoutStatus.Succeeded,
        _ => payout.Status == PayoutStatus.Failed,
    };

    [LoggerMessage(Level = LogLevel.Information, Message = "Payout {PayoutId} for withdrawal {WithdrawalId}: bank answered {Outcome} for attempt {Attempt}; payout {Status}")]
    private static partial void LogApplied(ILogger logger, Guid payoutId, Guid withdrawalId, BankOutcome outcome, int attempt, PayoutStatus status);

    [LoggerMessage(Level = LogLevel.Information, Message = "Payout {PayoutId} is {Status} already; the bank's {Outcome} changes nothing")]
    private static partial void LogAlreadyFinal(ILogger logger, Guid payoutId, PayoutStatus status, BankOutcome outcome);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Payout {PayoutId} is {Status} already; a contradicting bank answer {Outcome} (attempt {Attempt}) is ignored")]
    private static partial void LogContradicting(ILogger logger, Guid payoutId, PayoutStatus status, BankOutcome outcome, int attempt);

    [LoggerMessage(Level = LogLevel.Information, Message = "Payout {PayoutId}: a 503 for attempt {Attempt} is stale (latest attempt {Attempts}); ignored")]
    private static partial void LogStale(ILogger logger, Guid payoutId, int attempt, int attempts);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Bank answer {Outcome} for unknown payout {PayoutId} ignored")]
    private static partial void LogUnknownPayout(ILogger logger, Guid payoutId, BankOutcome outcome);
}
