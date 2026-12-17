using Mehedi.Core.SharedKernel;
using Mehedi.Mediator;
using Microsoft.Extensions.Logging;
using Payout.Domain.Payouts;
using PayoutAggregate = Payout.Domain.Payouts.Payout;

namespace Payout.Application.UseCases.Payouts.Commands;

/// <summary>
/// Records the payout of a withdrawal (from <c>wallet.payout-requested.v1</c>). Idempotent on the withdrawal id: a
/// second request for the same withdrawal changes nothing and answers with the first payout's id.
/// </summary>
public sealed record RequestPayoutCommand(Guid WithdrawalId, Guid WalletId, long Amount, string Currency, string BeneficiaryRef)
    : IRequest<RequestPayoutResult>;

/// <param name="PayoutId">The withdrawal's payout.</param>
/// <param name="Created"><see langword="false"/> if the request was a duplicate.</param>
public sealed record RequestPayoutResult(Guid PayoutId, bool Created);

public sealed partial class RequestPayoutCommandHandler(
    IPayoutRepository payouts,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider,
    ILogger<RequestPayoutCommandHandler> logger) : IRequestHandler<RequestPayoutCommand, RequestPayoutResult>
{
    public async Task<RequestPayoutResult> Handle(RequestPayoutCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // The unique index on withdrawal_id backs this check: two different events for one withdrawal racing past it
        // make the second insert fail; the consumer retries it and lands here.
        var existing = await payouts.FindIdByWithdrawalAsync(request.WithdrawalId, cancellationToken).ConfigureAwait(false);
        if (existing is { } payoutId)
        {
            LogDuplicate(logger, request.WithdrawalId, payoutId);
            return new RequestPayoutResult(payoutId, Created: false);
        }

        var payout = PayoutAggregate.Request(
            Guid.CreateVersion7(),
            request.WithdrawalId,
            request.WalletId,
            request.Amount,
            request.Currency,
            request.BeneficiaryRef,
            timeProvider.GetUtcNow().UtcDateTime);

        payouts.Add(payout);
        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        LogRequested(logger, payout.Id, request.WithdrawalId);
        return new RequestPayoutResult(payout.Id, Created: true);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Payout {PayoutId} requested for withdrawal {WithdrawalId}")]
    private static partial void LogRequested(ILogger logger, Guid payoutId, Guid withdrawalId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Duplicate payout request for withdrawal {WithdrawalId} ignored (payout {PayoutId})")]
    private static partial void LogDuplicate(ILogger logger, Guid withdrawalId, Guid payoutId);
}
