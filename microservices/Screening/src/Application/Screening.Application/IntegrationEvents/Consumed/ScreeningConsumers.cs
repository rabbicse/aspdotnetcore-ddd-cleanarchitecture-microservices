using Mehedi.EventBus;
using Mehedi.Mediator;
using Screening.Application.UseCases.Screenings.Commands;
using Screening.Application.UseCases.Screenings.DTOs;

namespace Screening.Application.IntegrationEvents.Consumed;

/// <summary>
/// Onboarding screening (cases 1–2): every <c>kyc.customer-created.v1</c> and <c>kyc.customer-updated.v1</c> becomes a
/// <see cref="ScreenCustomerCommand"/>. Screening.Worker runs it behind the idempotent inbox, so the check, its outbox
/// row and the inbox mark commit together.
/// </summary>
/// <remarks>
/// A failure propagates: the consumer retries the message, then dead-letters it to <c>screening.dlq</c>. The names in
/// these two events go into the command only; nothing here logs them.
/// </remarks>
public sealed class CustomerScreeningConsumer(ISender sender) :
    IIntegrationEventHandler<CustomerCreatedIntegrationEvent>,
    IIntegrationEventHandler<CustomerUpdatedIntegrationEvent>
{
    public Task HandleAsync(CustomerCreatedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);
        ArgumentNullException.ThrowIfNull(context);
        return ScreenAsync(@event.CustomerId, @event.FirstName, @event.LastName, context, @event.OccurredOnUtc, cancellationToken);
    }

    public Task HandleAsync(CustomerUpdatedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);
        ArgumentNullException.ThrowIfNull(context);
        return ScreenAsync(@event.CustomerId, @event.FirstName, @event.LastName, context, @event.OccurredOnUtc, cancellationToken);
    }

    private Task<ScreeningOutcome> ScreenAsync(
        Guid customerId, string firstName, string lastName, ConsumeContext context, DateTime occurredOnUtc, CancellationToken cancellationToken) =>
        sender.Send(new ScreenCustomerCommand(customerId, firstName, lastName, context.EventId, occurredOnUtc), cancellationToken);
}

/// <summary>
/// Erasure on deletion: every <c>kyc.customer-deleted.v1</c> becomes a <see cref="ForgetCustomerNameCommand"/>, which
/// erases (NULL) the screened name of the customer's checks. Behind the inbox like the other consumers; idempotent by
/// state, so a redelivery (or the same deletion under another event id) changes nothing.
/// </summary>
public sealed class CustomerErasureConsumer(ISender sender) : IIntegrationEventHandler<CustomerDeletedIntegrationEvent>
{
    public Task HandleAsync(CustomerDeletedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);
        ArgumentNullException.ThrowIfNull(context);
        return sender.Send(new ForgetCustomerNameCommand(@event.CustomerId, context.EventId), cancellationToken);
    }
}

/// <summary>
/// Transfer screening (cases 4–5): every <c>wallet.transfer-screening-requested.v1</c> on <c>screening.requests</c>
/// becomes a <see cref="ScreenTransferCommand"/>; the answer goes back on <c>screening.results</c> keyed by transfer id.
/// </summary>
public sealed class TransferScreeningConsumer(ISender sender) : IIntegrationEventHandler<TransferScreeningRequestedIntegrationEvent>
{
    public Task HandleAsync(TransferScreeningRequestedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);
        ArgumentNullException.ThrowIfNull(context);

        return sender.Send(
            new ScreenTransferCommand(
                @event.TransferId,
                @event.SenderCustomerId,
                @event.RecipientCustomerId,
                @event.Amount,
                @event.Currency,
                context.EventId,
                @event.OccurredOnUtc),
            cancellationToken);
    }
}
