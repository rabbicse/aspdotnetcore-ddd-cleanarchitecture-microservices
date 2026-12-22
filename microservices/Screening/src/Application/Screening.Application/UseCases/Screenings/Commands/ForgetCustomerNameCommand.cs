using FluentValidation;
using Mehedi.Core.SharedKernel;
using Mehedi.Mediator;
using Microsoft.Extensions.Logging;
using Screening.Domain.ScreeningChecks;

namespace Screening.Application.UseCases.Screenings.Commands;

/// <summary>
/// Erase the screened name of a deleted customer's checks now (sent for <c>kyc.customer-deleted.v1</c>), instead of
/// waiting for the 30-day purge. Returns how many checks lost their name.
/// </summary>
/// <param name="SourceEventId">The <c>event-id</c> of the KYC event (for the log; the inbox already deduplicates).</param>
public sealed record ForgetCustomerNameCommand(Guid CustomerId, Guid SourceEventId) : IRequest<int>;

public sealed class ForgetCustomerNameCommandValidator : AbstractValidator<ForgetCustomerNameCommand>
{
    public ForgetCustomerNameCommandValidator()
    {
        RuleFor(command => command.CustomerId).NotEmpty();
    }
}

/// <summary>
/// Applies <see cref="ScreeningCheck.ForgetName"/> to every customer check of the customer that
/// still holds a name and saves them in one unit of work (inside the inbox transaction, so the erasure and the inbox
/// mark commit together). The outcome, reason code, ids and times stay, so a transfer involving the customer is still
/// screened against their past result. No event is raised (nothing outside Screening holds the name); the
/// <c>screening-checks</c> index follows the rows through CDC.
/// </summary>
/// <remarks>
/// Idempotent by state: a redelivered or repeated deletion finds no name left and writes nothing. A customer Screening
/// never screened is not an error. If the 30-day purge erases one of the names first, the save fails with
/// <see cref="Domain.SeedWork.ConcurrencyConflictException"/> (<c>screened_name</c> is the check's concurrency token),
/// nothing is saved, and the consumer retries the message, which then finds only the names still left. Logs ids and
/// counts only.
/// </remarks>
public sealed partial class ForgetCustomerNameCommandHandler(
    IScreeningCheckRepository checks,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider,
    ILogger<ForgetCustomerNameCommandHandler> logger) : IRequestHandler<ForgetCustomerNameCommand, int>
{
    public async Task<int> Handle(ForgetCustomerNameCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var holdingName = await checks.ListCustomerChecksHoldingNameAsync(request.CustomerId, cancellationToken);
        if (holdingName.Count == 0)
        {
            LogNothingToErase(logger, request.CustomerId, request.SourceEventId);
            return 0;
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        foreach (var check in holdingName)
        {
            check.ForgetName(now);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        LogErased(logger, holdingName.Count, request.CustomerId, request.SourceEventId);
        return holdingName.Count;
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Erased the screened name of {Count} checks of deleted customer {CustomerId} (event {EventId})")]
    private static partial void LogErased(ILogger logger, int count, Guid customerId, Guid eventId);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Deleted customer {CustomerId} (event {EventId}) has no screened name left to erase")]
    private static partial void LogNothingToErase(ILogger logger, Guid customerId, Guid eventId);
}
