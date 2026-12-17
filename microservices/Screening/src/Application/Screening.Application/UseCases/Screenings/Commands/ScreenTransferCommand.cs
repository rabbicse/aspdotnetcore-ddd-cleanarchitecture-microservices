using FluentValidation;
using Mehedi.Core.SharedKernel;
using Mehedi.Mediator;
using Microsoft.Extensions.Logging;
using Screening.Application.UseCases.Screenings.DTOs;
using Screening.Application.UseCases.Screenings.Repositories;
using Screening.Domain.ScreeningChecks;

namespace Screening.Application.UseCases.Screenings.Commands;

/// <summary>Screen a transfer (cases 4–5): sent for <c>wallet.transfer-screening-requested.v1</c>.</summary>
public sealed record ScreenTransferCommand(
    Guid TransferId,
    Guid SenderCustomerId,
    Guid RecipientCustomerId,
    long Amount,
    string Currency,
    Guid SourceEventId,
    DateTime RequestedOnUtc) : IRequest<ScreeningOutcome>;

public sealed class ScreenTransferCommandValidator : AbstractValidator<ScreenTransferCommand>
{
    public ScreenTransferCommandValidator()
    {
        RuleFor(command => command.TransferId).NotEmpty();
        RuleFor(command => command.SenderCustomerId).NotEmpty();
        RuleFor(command => command.RecipientCustomerId).NotEmpty();
        RuleFor(command => command.SourceEventId).NotEmpty();
        RuleFor(command => command.Amount).GreaterThan(0);
        RuleFor(command => command.Currency).Equal(TransferRules.Currency);
    }
}

/// <summary>
/// Applies <see cref="TransferRules"/> (amount over the limit; recipient or sender flagged at onboarding, from their
/// latest customer checks), stores the check, and stages <c>screening.transfer-cleared.v1</c> or
/// <c>screening.transfer-flagged.v1</c> in the outbox, in one transaction.
/// </summary>
/// <remarks>
/// A transfer is screened once (unique index on <c>transfer_id</c>). A second request for a transfer that has a check
/// (a redelivery past the inbox, or Wallet asking again under a new event id) is not screened again: the stored result
/// is re-sent unchanged (<see cref="ScreeningCheck.ResendResult"/>: same screening id, so the same <c>event-id</c>,
/// outcome and time). A requester that lost the first answer gets it; one that has it drops the copy in its inbox.
/// Never a new decision, never an error. A customer Screening has never seen counts as not flagged.
/// </remarks>
public sealed partial class ScreenTransferCommandHandler(
    IScreeningCheckRepository checks,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider,
    ILogger<ScreenTransferCommandHandler> logger) : IRequestHandler<ScreenTransferCommand, ScreeningOutcome>
{
    public async Task<ScreeningOutcome> Handle(ScreenTransferCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (await checks.FindByTransferAsync(request.TransferId, cancellationToken) is { } existing)
        {
            if (existing.Amount != request.Amount
                || existing.SenderCustomerId != request.SenderCustomerId
                || existing.RecipientCustomerId != request.RecipientCustomerId)
            {
                LogDifferentRequest(logger, request.TransferId, existing.Id);
            }

            existing.ResendResult();
            await unitOfWork.SaveChangesAsync(cancellationToken);

            LogAlreadyScreened(logger, request.TransferId, existing.Id);
            return ScreeningOutcome.From(existing, alreadyScreened: true);
        }

        var senderFlagged = await IsFlaggedAsync(request.SenderCustomerId, cancellationToken);
        var recipientFlagged = await IsFlaggedAsync(request.RecipientCustomerId, cancellationToken);

        var now = timeProvider.GetUtcNow();
        var check = ScreeningCheck.ScreenTransfer(
            Guid.CreateVersion7(now),
            request.TransferId,
            request.SenderCustomerId,
            request.RecipientCustomerId,
            request.Amount,
            request.Currency,
            senderFlagged,
            recipientFlagged,
            request.SourceEventId,
            request.RequestedOnUtc,
            now.UtcDateTime);

        checks.Add(check);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        LogScreened(logger, request.TransferId, check.Id, check.Status, check.ReasonCode);
        return ScreeningOutcome.From(check, alreadyScreened: false);
    }

    private async Task<bool> IsFlaggedAsync(Guid customerId, CancellationToken cancellationToken) =>
        (await checks.FindLatestForCustomerAsync(customerId, cancellationToken))?.IsFlagged == true;

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Transfer {TransferId} screened by check {ScreeningId}: {Status} {ReasonCode}")]
    private static partial void LogScreened(ILogger logger, Guid transferId, Guid screeningId, ScreeningStatus status, string? reasonCode);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Transfer {TransferId} was screened before by check {ScreeningId}; its result is sent again")]
    private static partial void LogAlreadyScreened(ILogger logger, Guid transferId, Guid screeningId);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Transfer {TransferId} was asked about again with different parties or amount; check {ScreeningId} stands")]
    private static partial void LogDifferentRequest(ILogger logger, Guid transferId, Guid screeningId);
}
