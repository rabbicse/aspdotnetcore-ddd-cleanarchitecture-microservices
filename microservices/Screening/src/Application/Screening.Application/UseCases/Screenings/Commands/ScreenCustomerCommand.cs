using FluentValidation;
using Mehedi.Core.SharedKernel;
using Mehedi.Mediator;
using Microsoft.Extensions.Logging;
using Screening.Application.UseCases.Screenings.DTOs;
using Screening.Application.UseCases.Screenings.Repositories;
using Screening.Domain.ScreeningChecks;

namespace Screening.Application.UseCases.Screenings.Commands;

/// <summary>
/// Screen a customer's name (cases 1–2): sent for <c>kyc.customer-created.v1</c> and <c>kyc.customer-updated.v1</c>.
/// </summary>
/// <param name="SourceEventId">The <c>event-id</c> of the KYC event: a second request with the same id is a no-op.</param>
/// <param name="RequestedOnUtc">The KYC event's <c>occurred-on</c>.</param>
public sealed record ScreenCustomerCommand(
    Guid CustomerId,
    string FirstName,
    string LastName,
    Guid SourceEventId,
    DateTime RequestedOnUtc) : IRequest<ScreeningOutcome>
{
    /// <summary>Ids only: the name must never reach a log line through a record's generated ToString.</summary>
    public override string ToString() => $"{nameof(ScreenCustomerCommand)} {{ CustomerId = {CustomerId}, SourceEventId = {SourceEventId} }}";
}

public sealed class ScreenCustomerCommandValidator : AbstractValidator<ScreenCustomerCommand>
{
    public ScreenCustomerCommandValidator()
    {
        RuleFor(command => command.CustomerId).NotEmpty();
        RuleFor(command => command.SourceEventId).NotEmpty();

        // The default messages never repeat the value, so a failure (and its dead letter) carries no name.
        RuleFor(command => command.FirstName).NotEmpty().MaximumLength(100);
        RuleFor(command => command.LastName).NotEmpty().MaximumLength(100);
    }
}

/// <summary>
/// Matches the normalised name against the sanctions list, stores the check, and stages
/// <c>screening.customer-cleared.v1</c> or <c>screening.customer-flagged.v1</c> in the outbox, in one transaction.
/// Every request is a new check (a changed name is screened again); a redelivered request is not.
/// </summary>
public sealed partial class ScreenCustomerCommandHandler(
    IScreeningCheckRepository checks,
    SanctionsList sanctions,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider,
    ILogger<ScreenCustomerCommandHandler> logger) : IRequestHandler<ScreenCustomerCommand, ScreeningOutcome>
{
    public async Task<ScreeningOutcome> Handle(ScreenCustomerCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (await checks.FindBySourceEventAsync(request.SourceEventId, cancellationToken) is { } existing)
        {
            LogAlreadyScreened(logger, request.SourceEventId, existing.Id);
            return ScreeningOutcome.From(existing, alreadyScreened: true);
        }

        var now = timeProvider.GetUtcNow();
        var check = ScreeningCheck.ScreenCustomer(
            Guid.CreateVersion7(now),
            request.CustomerId,
            ScreenedName.From(request.FirstName, request.LastName),
            sanctions,
            request.SourceEventId,
            request.RequestedOnUtc,
            now.UtcDateTime);

        checks.Add(check);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        LogScreened(logger, check.CustomerId, check.Id, check.Status, check.ReasonCode);
        return ScreeningOutcome.From(check, alreadyScreened: false);
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Customer {CustomerId} screened by check {ScreeningId}: {Status} {ReasonCode}")]
    private static partial void LogScreened(ILogger logger, Guid? customerId, Guid screeningId, ScreeningStatus status, string? reasonCode);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Event {SourceEventId} was screened before by check {ScreeningId}; nothing to do")]
    private static partial void LogAlreadyScreened(ILogger logger, Guid sourceEventId, Guid screeningId);
}
