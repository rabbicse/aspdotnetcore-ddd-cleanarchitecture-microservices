using FluentValidation;
using Mehedi.Core.SharedKernel;
using Mehedi.Mediator;
using Microsoft.Extensions.Logging;
using Screening.Application.UseCases.Sanctions.Queries;
using Screening.Application.UseCases.Sanctions.Repositories;
using Screening.Application.UseCases.Screenings.DTOs;
using Screening.Application.UseCases.Screenings.Repositories;
using Screening.Domain.ScreeningChecks;

namespace Screening.Application.UseCases.Screenings.Commands;

/// <summary>
/// Screen a customer's name (cases 1–2): sent for <c>kyc.customer-created.v1</c> and <c>kyc.customer-updated.v1</c>.
/// </summary>
/// <param name="SourceEventId">The <c>event-id</c> of the KYC event: a second request with the same id is a no-op.</param>
/// <param name="RequestedOnUtc">
/// The KYC event's <c>occurred-on</c>: when KYC changed the details, so the version of the details being screened.
/// </param>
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
/// Matches the normalised name against the sanctions list (candidates from the Elasticsearch index, decided by
/// <see cref="Domain.Sanctions.SanctionsMatchRule"/>), stores the check, and stages
/// <c>screening.customer-cleared.v1</c> or <c>screening.customer-flagged.v1</c> in the outbox, in one transaction.
/// </summary>
/// <remarks>
/// One check per version of the customer's details (<see cref="ScreenCustomerCommand.RequestedOnUtc"/>). Nothing is
/// screened or published when:
/// <list type="bullet">
/// <item>the event was handled before (same <c>event-id</c>, past the inbox);</item>
/// <item>the same version was screened already (KYC published the change twice, under another event id): a second,
/// identical result would be a duplicate;</item>
/// <item>a newer version was screened already (the older event arrived late): its result would contradict the
/// current one, and KYC could not tell it is stale, since a result's time is when Screening decided.</item>
/// </list>
/// The unique index on (customer, version) backs the second rule if two deliveries race.
/// <para>
/// Never a "cleared" by default: if the sanctions index has not caught up with the table
/// (<see cref="SanctionsIndexNotReadyException"/>) or cannot be searched (<see cref="SearchUnavailableException"/>),
/// the handler throws, nothing is stored or published, and the consumer retries the message (then dead-letters it):
/// the customer stays without a result rather than being cleared by a search that did not happen.
/// </para>
/// </remarks>
public sealed partial class ScreenCustomerCommandHandler(
    IScreeningCheckRepository checks,
    SanctionsIndexReadiness sanctionsIndex,
    ISanctionsMatcher sanctions,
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

        var latest = await checks.FindLatestForCustomerAsync(request.CustomerId, cancellationToken);
        if (latest is not null && latest.CoversDetailsOf(request.RequestedOnUtc))
        {
            LogSupersededOrDuplicate(logger, request.CustomerId, request.SourceEventId, latest.Id);
            return ScreeningOutcome.From(latest, alreadyScreened: true);
        }

        // An entry added a moment ago, or the whole list during the CDC snapshot, may not be indexed yet: screening
        // now could miss it. Throwing makes the consumer retry until the index has caught up.
        var sync = await sanctionsIndex.CheckAsync(cancellationToken);
        if (!sync.InSync)
        {
            LogIndexBehind(logger, request.CustomerId, sync.Table.Count, sync.Table.VersionSum, sync.Index.Count, sync.Index.VersionSum);
            throw new SanctionsIndexNotReadyException(
                $"The sanctions index is behind the table (table {sync.Table}, index {sync.Index}); the customer is screened once it caught up.");
        }

        var name = ScreenedName.From(request.FirstName, request.LastName);
        var candidates = await sanctions.FindCandidatesAsync(name, cancellationToken);

        var now = timeProvider.GetUtcNow();
        var check = ScreeningCheck.ScreenCustomer(
            Guid.CreateVersion7(now),
            request.CustomerId,
            name,
            candidates,
            request.SourceEventId,
            request.RequestedOnUtc,
            now.UtcDateTime);

        checks.Add(check);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        LogScreened(logger, check.CustomerId, check.Id, check.Status, check.ReasonCode, check.MatchedSanctionsEntryId, check.MatchScore);
        return ScreeningOutcome.From(check, alreadyScreened: false);
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Customer {CustomerId} screened by check {ScreeningId}: {Status} {ReasonCode} (entry {SanctionsEntryId}, score {MatchScore})")]
    private static partial void LogScreened(
        ILogger logger, Guid? customerId, Guid screeningId, ScreeningStatus status, string? reasonCode, Guid? sanctionsEntryId, double? matchScore);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Customer {CustomerId} not screened yet: the sanctions index ({IndexCount} entries, version sum {IndexVersionSum}) is behind the table ({TableCount}, {TableVersionSum})")]
    private static partial void LogIndexBehind(
        ILogger logger, Guid customerId, long tableCount, long tableVersionSum, long indexCount, long indexVersionSum);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Customer {CustomerId}: event {SourceEventId} asks for details already covered by check {ScreeningId} (same or newer version); nothing to do")]
    private static partial void LogSupersededOrDuplicate(ILogger logger, Guid customerId, Guid sourceEventId, Guid screeningId);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Event {SourceEventId} was screened before by check {ScreeningId}; nothing to do")]
    private static partial void LogAlreadyScreened(ILogger logger, Guid sourceEventId, Guid screeningId);
}
