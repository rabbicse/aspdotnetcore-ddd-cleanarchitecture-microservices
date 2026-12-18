using System.Globalization;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.Enums;
using KYC.Domain.SeedWork;
using Mehedi.EventBus;
using Microsoft.Extensions.Logging;

namespace KYC.Application.UseCases.Screening;

/// <summary>
/// Applies Screening's customer results (onboarding cases 1 and 2, docs/wallet/README.md): cleared verifies the
/// customer, flagged rejects it with a reason derived from the reason code. Runs in KYC.Worker (consumer group
/// <c>kyc-screening</c>) behind the inbox. The decision is appended to the customer's stream (and later published as
/// <c>kyc.customer-verified.v1</c> or <c>kyc.customer-rejected.v1</c>); the inbox mark commits after it, in the write
/// database. The two share no transaction (ADR 0006): a result redelivered after the append finds the customer
/// decided and changes nothing, and a concurrent change makes the append fail, so the consumer retries.
/// </summary>
/// <remarks>
/// <para>A result that no longer applies is acknowledged and changes nothing:</para>
/// <list type="bullet">
/// <item>the customer does not exist or was deleted;</item>
/// <item>the result is <b>stale</b>: the customer's details were changed after the screening happened
/// (<see cref="Customer.WasChangedAfter"/> against the result's <c>occurred-on</c>), so it was about details that are
/// no longer on file. Screening re-screens on <c>kyc.customer-updated.v1</c>, and that newer result decides;</item>
/// <item>the customer is already decided (verified or rejected, by an earlier result or by an operator);</item>
/// <item>the aggregate refuses the change (<see cref="DomainException"/>): a business rule, not a transient failure,
/// so retrying could never succeed.</item>
/// </list>
/// <para>Anything else (the database is down) propagates: the consumer retries with backoff, then dead-letters the
/// message to <c>kyc.dlq</c>. Logs carry ids and reason codes only.</para>
/// </remarks>
public sealed partial class ScreeningResultHandler(
    ICustomerRepository repository,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider,
    ILogger<ScreeningResultHandler> logger)
    : IIntegrationEventHandler<CustomerClearedIntegrationEvent>,
      IIntegrationEventHandler<CustomerFlaggedIntegrationEvent>
{
    public Task HandleAsync(CustomerClearedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);

        return ApplyAsync(
            @event.CustomerId, @event.ScreeningId, KYCStatus.Verified, ScreenedAt(@event, context), reasonCode: null,
            customer => customer.Verify(timeProvider), cancellationToken);
    }

    public Task HandleAsync(CustomerFlaggedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);

        var reason = ScreeningReasons.ToRejectionReason(@event.ReasonCode);
        return ApplyAsync(
            @event.CustomerId, @event.ScreeningId, KYCStatus.Rejected, ScreenedAt(@event, context), @event.ReasonCode,
            customer => customer.Reject(reason, timeProvider), cancellationToken);
    }

    /// <summary>
    /// When the screening happened: the <c>occurred-on</c> header, which the contract makes authoritative, or the
    /// payload's <c>occurredOnUtc</c> when the header is missing or unreadable.
    /// </summary>
    public static DateTime ScreenedAt(IntegrationEvent @event, ConsumeContext? context)
    {
        if (context?.Message.Headers.TryGetValue(EventHeaders.OccurredOn, out var header) == true
            && DateTimeOffset.TryParse(header, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var occurredOn))
        {
            return occurredOn.UtcDateTime;
        }

        return DateTime.SpecifyKind(@event.OccurredOnUtc, DateTimeKind.Utc);
    }

    private async Task ApplyAsync(
        Guid customerId,
        Guid screeningId,
        KYCStatus outcome,
        DateTime screenedAt,
        string? reasonCode,
        Action<Customer> decide,
        CancellationToken cancellationToken)
    {
        // The soft-delete filter hides deleted customers: they are "not found" here too.
        var customer = await repository.GetByIdAsync(customerId, cancellationToken);
        if (customer is null)
        {
            LogIgnored(logger, screeningId, customerId, outcome, "no such customer, or it was deleted");
            return;
        }

        if (customer.WasChangedAfter(screenedAt))
        {
            LogIgnored(logger, screeningId, customerId, outcome, "stale: the details changed after the screening");
            return;
        }

        if (customer.Status != KYCStatus.Pending)
        {
            LogIgnored(logger, screeningId, customerId, outcome,
                customer.Status == outcome ? "already in that state" : $"already {customer.Status}");
            return;
        }

        try
        {
            decide(customer);
        }
        catch (DomainException refused)
        {
            // A rule, not an outage: retrying would fail the same way, so acknowledge the message.
            LogRefused(logger, screeningId, customerId, outcome, refused.Message);
            return;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        LogApplied(logger, screeningId, customerId, outcome, reasonCode);
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Screening {ScreeningId}: customer {CustomerId} is now {Outcome} (reason code {ReasonCode})")]
    private static partial void LogApplied(ILogger logger, Guid screeningId, Guid customerId, KYCStatus outcome, string? reasonCode);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Screening {ScreeningId}: result {Outcome} for customer {CustomerId} ignored, {Why}")]
    private static partial void LogIgnored(ILogger logger, Guid screeningId, Guid customerId, KYCStatus outcome, string why);

    [LoggerMessage(Level = LogLevel.Warning,
        Message = "Screening {ScreeningId}: result {Outcome} for customer {CustomerId} refused by the domain: {Reason}")]
    private static partial void LogRefused(ILogger logger, Guid screeningId, Guid customerId, KYCStatus outcome, string reason);
}
