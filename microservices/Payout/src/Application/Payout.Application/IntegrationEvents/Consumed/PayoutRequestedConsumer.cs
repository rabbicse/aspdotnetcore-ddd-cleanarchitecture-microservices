using Mehedi.EventBus;
using Mehedi.Mediator;
using Payout.Application.UseCases.Payouts.Commands;

namespace Payout.Application.IntegrationEvents.Consumed;

/// <summary>
/// <c>wallet.payout-requested.v1</c>: records the withdrawal's payout (idempotent on the withdrawal id). Payout.Worker
/// runs it behind the inbox, so the payout row and the inbox row are written in one transaction; the processor then
/// picks the payout up from the table.
/// </summary>
public sealed class PayoutRequestedConsumer(ISender sender) : IIntegrationEventHandler<PayoutRequestedIntegrationEvent>
{
    public async Task HandleAsync(PayoutRequestedIntegrationEvent @event, ConsumeContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);

        await sender.Send(
            new RequestPayoutCommand(@event.WithdrawalId, @event.WalletId, @event.Amount, @event.Currency, @event.BeneficiaryRef),
            cancellationToken).ConfigureAwait(false);
    }
}
