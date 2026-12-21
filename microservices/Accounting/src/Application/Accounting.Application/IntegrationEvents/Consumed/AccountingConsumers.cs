using Accounting.Application.UseCases.Posting;
using Mehedi.EventBus;
using Mehedi.Mediator;

namespace Accounting.Application.IntegrationEvents.Consumed;

/// <summary>
/// Accounting.Worker's consumer: every event it reads is translated (<see cref="AccountingEventTranslator"/>) into
/// one <see cref="RecordAccountingEventCommand"/>. It runs behind the idempotent inbox (the entry and the inbox row
/// commit together), and the command is idempotent on business keys, so a redelivery or the same fact under a new
/// event id posts nothing. A failure throws: the transport retries with backoff, then dead-letters to accounting.dlq.
/// </summary>
public sealed class AccountingConsumer(ISender sender) :
    IIntegrationEventHandler<WalletToppedUpIntegrationEvent>,
    IIntegrationEventHandler<TransferScreeningRequestedIntegrationEvent>,
    IIntegrationEventHandler<TransferCompletedIntegrationEvent>,
    IIntegrationEventHandler<TransferRejectedIntegrationEvent>,
    IIntegrationEventHandler<PayoutRequestedIntegrationEvent>,
    IIntegrationEventHandler<WithdrawalCompletedIntegrationEvent>,
    IIntegrationEventHandler<WithdrawalFailedIntegrationEvent>,
    IIntegrationEventHandler<PayoutSucceededIntegrationEvent>,
    IIntegrationEventHandler<PayoutFailedIntegrationEvent>
{
    public Task HandleAsync(WalletToppedUpIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken) =>
        Record(AccountingEventTranslator.For(@event, Id(@event, context)), cancellationToken);

    public Task HandleAsync(TransferScreeningRequestedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken) =>
        Record(AccountingEventTranslator.For(@event, Id(@event, context)), cancellationToken);

    public Task HandleAsync(TransferCompletedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken) =>
        Record(AccountingEventTranslator.For(@event, Id(@event, context)), cancellationToken);

    public Task HandleAsync(TransferRejectedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken) =>
        Record(AccountingEventTranslator.For(@event, Id(@event, context)), cancellationToken);

    public Task HandleAsync(PayoutRequestedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken) =>
        Record(AccountingEventTranslator.For(@event, Id(@event, context)), cancellationToken);

    public Task HandleAsync(WithdrawalCompletedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken) =>
        Record(AccountingEventTranslator.For(@event, Id(@event, context)), cancellationToken);

    public Task HandleAsync(WithdrawalFailedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken) =>
        Record(AccountingEventTranslator.For(@event, Id(@event, context)), cancellationToken);

    public Task HandleAsync(PayoutSucceededIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken) =>
        Record(AccountingEventTranslator.For(@event, Id(@event, context)), cancellationToken);

    public Task HandleAsync(PayoutFailedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken) =>
        Record(AccountingEventTranslator.For(@event, Id(@event, context)), cancellationToken);

    private async Task Record(RecordAccountingEventCommand command, CancellationToken cancellationToken) =>
        await sender.Send(command, cancellationToken).ConfigureAwait(false);

    private static Guid Id(IntegrationEvent @event, ConsumeContext context)
    {
        ArgumentNullException.ThrowIfNull(@event);
        ArgumentNullException.ThrowIfNull(context);
        return context.EventId;
    }
}
