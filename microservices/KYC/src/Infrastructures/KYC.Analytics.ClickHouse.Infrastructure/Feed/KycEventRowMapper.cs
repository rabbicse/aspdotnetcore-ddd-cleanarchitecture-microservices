using KYC.Application.UseCases.Customers.IntegrationEvents;
using KYC.Application.UseCases.Customers.Projections;
using KYC.Domain.Enums;

namespace KYC.Analytics.ClickHouse.Infrastructure.Feed;

/// <summary>Maps customer events onto fact-table rows, dropping every piece of personal data.</summary>
public static class KycEventRowMapper
{
    /// <summary>The row for <paramref name="context"/>, or <c>null</c> for an event analytics does not record.</summary>
    /// <remarks>
    /// The status is the one the event announced. Country and age band come from the customer's current state (only the
    /// band, never the birth date), and are empty when the customer no longer exists in the write model.
    /// </remarks>
    public static KycEventRow? ToRow(CustomerProjectionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var (eventType, status) = context.Event switch
        {
            CustomerCreatedIntegrationEvent created => (KycEventTypes.Created, created.Status),
            CustomerUpdatedIntegrationEvent updated => (KycEventTypes.Updated, updated.Status),
            CustomerVerifiedIntegrationEvent => (KycEventTypes.Verified, KYCStatus.Verified.ToString()),
            CustomerRejectedIntegrationEvent => (KycEventTypes.Rejected, KYCStatus.Rejected.ToString()),
            CustomerDeletedIntegrationEvent => (KycEventTypes.Deleted, context.Customer?.Status ?? string.Empty),
            _ => (null, null),
        };
        if (eventType is null)
        {
            return null;
        }

        var occurredOn = ToUtc(context.Event.OccurredOnUtc);
        var customer = context.Customer;
        return new KycEventRow(
            context.Event.EventId,
            context.CustomerId,
            eventType,
            status!,
            customer?.Country ?? string.Empty,
            customer is null ? string.Empty : AgeBand.Of(customer.DateOfBirth, DateOnly.FromDateTime(occurredOn)),
            occurredOn);
    }

    private static DateTime ToUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };
}
