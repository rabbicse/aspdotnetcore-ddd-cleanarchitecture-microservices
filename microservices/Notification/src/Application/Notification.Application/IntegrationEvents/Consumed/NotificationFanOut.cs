using Mehedi.EventBus;
using Mehedi.Mediator;
using Notification.Application.UseCases.Notifications.Commands;
using Notification.Application.UseCases.Notifications.Templates;
using Notification.Domain.Notifications;

namespace Notification.Application.IntegrationEvents.Consumed;

/// <summary>
/// Turns each consumed event into the notifications it causes (the fan-out) and sends them with
/// <see cref="SendNotificationCommand"/>: one per event, two for a completed transfer (sender, then recipient).
/// </summary>
/// <remarks>
/// Notification.Worker runs it behind the idempotent inbox: an event already handled is skipped before it gets here.
/// A failed send throws, so the consumer retries the event; notifications already sent are not sent again (see
/// <see cref="SendNotificationCommandHandler"/>), and after the last attempt the event goes to <c>notification.dlq</c>.
/// </remarks>
public sealed class NotificationFanOut(ISender sender) :
    IIntegrationEventHandler<CustomerRejectedIntegrationEvent>,
    IIntegrationEventHandler<WalletOpenedIntegrationEvent>,
    IIntegrationEventHandler<WalletToppedUpIntegrationEvent>,
    IIntegrationEventHandler<TransferCompletedIntegrationEvent>,
    IIntegrationEventHandler<TransferRejectedIntegrationEvent>,
    IIntegrationEventHandler<WithdrawalCompletedIntegrationEvent>,
    IIntegrationEventHandler<WithdrawalFailedIntegrationEvent>
{
    public Task HandleAsync(CustomerRejectedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);
        return SendAsync(context, @event.CustomerId, NotificationTemplate.KycRejected, TemplateData.None, cancellationToken);
    }

    public Task HandleAsync(WalletOpenedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);
        return SendAsync(context, @event.CustomerId, NotificationTemplate.Welcome,
            new TemplateData(Currency: @event.Currency), cancellationToken);
    }

    public Task HandleAsync(WalletToppedUpIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);
        return SendAsync(context, @event.CustomerId, NotificationTemplate.ToppedUp,
            new TemplateData(@event.Amount, @event.Currency, Balance: @event.Balance, Reference: @event.TopUpId), cancellationToken);
    }

    public async Task HandleAsync(TransferCompletedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);
        var data = new TemplateData(@event.Amount, @event.Currency, Reference: @event.TransferId);

        // Sender first, then recipient. If the recipient's email fails, the retry skips the sender's (already sent).
        await SendAsync(context, @event.SenderCustomerId, NotificationTemplate.TransferSent, data, cancellationToken).ConfigureAwait(false);
        await SendAsync(context, @event.RecipientCustomerId, NotificationTemplate.TransferReceived, data, cancellationToken).ConfigureAwait(false);
    }

    public Task HandleAsync(TransferRejectedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);
        return SendAsync(context, @event.SenderCustomerId, NotificationTemplate.TransferRejected,
            new TemplateData(@event.Amount, @event.Currency, ReasonCode: @event.ReasonCode, Reference: @event.TransferId), cancellationToken);
    }

    public Task HandleAsync(WithdrawalCompletedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);
        return SendAsync(context, @event.CustomerId, NotificationTemplate.WithdrawalCompleted,
            new TemplateData(@event.Amount, @event.Currency, Reference: @event.WithdrawalId), cancellationToken);
    }

    public Task HandleAsync(WithdrawalFailedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);
        return SendAsync(context, @event.CustomerId, NotificationTemplate.WithdrawalFailed,
            new TemplateData(@event.Amount, @event.Currency, ReasonCode: @event.ReasonCode, Reference: @event.WithdrawalId), cancellationToken);
    }

    private Task<SendNotificationOutcome> SendAsync(
        ConsumeContext context, Guid customerId, NotificationTemplate template, TemplateData data, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        // Keyed by the same event id the inbox records.
        return sender.Send(
            new SendNotificationCommand(context.EventId, context.EventName, customerId, template, data),
            cancellationToken);
    }
}
