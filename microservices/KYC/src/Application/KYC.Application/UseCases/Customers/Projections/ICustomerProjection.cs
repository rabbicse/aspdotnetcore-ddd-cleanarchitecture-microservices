using KYC.Application.UseCases.Customers.IntegrationEvents;

namespace KYC.Application.UseCases.Customers.Projections;

/// <summary>One customer event, with the customer's state at the time it is projected.</summary>
/// <param name="Event">The integration event that triggered the projection.</param>
/// <param name="Customer">
/// The customer's current state, or <see langword="null"/> when it is gone (deleted, or never committed). Projections
/// write this state rather than the event's, so they converge on the write model whatever order or how many times
/// events arrive.
/// </param>
public sealed record CustomerProjectionContext(CustomerIntegrationEvent Event, CustomerSnapshot? Customer)
{
    public Guid CustomerId => Event.CustomerId;

    /// <summary>True when the read side should forget the customer.</summary>
    public bool IsGone => Customer is null || Customer.IsDeleted;
}

/// <summary>A read-side model kept in step with the customers (the MongoDB read model, the search index, analytics).</summary>
/// <remarks>
/// Implementations must be idempotent: delivery is at least once, and a failed projection is retried with all the
/// others. Throw to have the message retried (and dead-lettered after the last attempt); never swallow a failure.
/// </remarks>
public interface ICustomerProjection
{
    Task ProjectAsync(CustomerProjectionContext context, CancellationToken cancellationToken);
}
