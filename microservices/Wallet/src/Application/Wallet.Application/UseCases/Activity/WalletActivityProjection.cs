using Mehedi.EventBus;
using Wallet.Application.IntegrationEvents;

namespace Wallet.Application.UseCases.Activity;

/// <summary>
/// Turns one of Wallet's own integration events (<c>wallet.events</c>) into the feed rows it stands for: one row for the
/// wallet the event is about, two for a completed transfer (sender and recipient). The event's id and
/// <c>occurredOnUtc</c> become the rows' identity, so projecting it again yields the same rows. Events that are not
/// activity (the request events on other topics) give none.
/// </summary>
public static class WalletActivityProjection
{
    /// <summary>The events the feed is built from: every event Wallet publishes on <c>wallet.events</c>.</summary>
    public static IReadOnlySet<Type> ProjectedEvents { get; } = new HashSet<Type>
    {
        typeof(WalletOpenedIntegrationEvent),
        typeof(WalletToppedUpIntegrationEvent),
        typeof(TopUpDeclinedIntegrationEvent),
        typeof(TransferCompletedIntegrationEvent),
        typeof(TransferRejectedIntegrationEvent),
        typeof(WithdrawalCompletedIntegrationEvent),
        typeof(WithdrawalFailedIntegrationEvent),
    };

    public static IReadOnlyList<WalletActivityEntry> EntriesFor(IntegrationEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);
        var at = DateTime.SpecifyKind(@event.OccurredOnUtc, DateTimeKind.Utc);

        return @event switch
        {
            WalletOpenedIntegrationEvent e =>
                [new(e.WalletId, e.EventId, at, WalletActivityKind.Opened, e.WalletId, null, 0, 0, e.Currency, 0, null)],

            WalletToppedUpIntegrationEvent e =>
                [new(e.WalletId, e.EventId, at, WalletActivityKind.ToppedUp, e.TopUpId, null, e.Amount, e.Amount, e.Currency,
                    e.Balance, null)],

            TopUpDeclinedIntegrationEvent e =>
                [new(e.WalletId, e.EventId, at, WalletActivityKind.TopUpDeclined, e.TopUpId, null, e.Amount, 0, e.Currency,
                    null, e.ReasonCode)],

            TransferCompletedIntegrationEvent e =>
            [
                new(e.SenderWalletId, e.EventId, at, WalletActivityKind.TransferSent, e.TransferId, e.RecipientWalletId,
                    e.Amount, -e.Amount, e.Currency, null, null),
                new(e.RecipientWalletId, e.EventId, at, WalletActivityKind.TransferReceived, e.TransferId, e.SenderWalletId,
                    e.Amount, e.Amount, e.Currency, null, null),
            ],

            TransferRejectedIntegrationEvent e =>
                [new(e.SenderWalletId, e.EventId, at, WalletActivityKind.TransferRejected, e.TransferId, null, e.Amount, 0,
                    e.Currency, null, e.ReasonCode)],

            WithdrawalCompletedIntegrationEvent e =>
                [new(e.WalletId, e.EventId, at, WalletActivityKind.WithdrawalCompleted, e.WithdrawalId, null, e.Amount,
                    -e.Amount, e.Currency, null, null)],

            WithdrawalFailedIntegrationEvent e =>
                [new(e.WalletId, e.EventId, at, WalletActivityKind.WithdrawalFailed, e.WithdrawalId, null, e.Amount, 0,
                    e.Currency, null, e.ReasonCode)],

            _ => [],
        };
    }
}
