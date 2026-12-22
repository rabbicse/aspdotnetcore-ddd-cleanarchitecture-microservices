using Mehedi.EventBus;
using Mehedi.Mediator;
using NSubstitute;
using Notification.Application.IntegrationEvents.Consumed;
using Notification.Application.UseCases.Notifications.Commands;
using Notification.Domain.Notifications;

namespace Notification.Application.UnitTests;

public class NotificationFanOutTests
{
    private readonly ISender _sender = Substitute.For<ISender>();
    private readonly List<SendNotificationCommand> _sent = [];

    public NotificationFanOutTests() =>
        _sender.Send(Arg.Do<SendNotificationCommand>(_sent.Add), Arg.Any<CancellationToken>())
            .Returns(SendNotificationOutcome.Sent);

    private NotificationFanOut FanOut() => new(_sender);

    private static string KeyOf(SendNotificationCommand command) =>
        DeduplicationKey.Create(command.Template, command.Reference).Value;

    private static ConsumeContext Context(IntegrationEvent @event, string eventName) => new()
    {
        Message = new IncomingMessage("wallet.events", "key", ReadOnlyMemory<byte>.Empty, new Dictionary<string, string>()),
        ConsumerName = "notification",
        EventName = eventName,
        Event = @event,
        Services = Substitute.For<IServiceProvider>(),
    };

    [Fact]
    public async Task Wallet_opened_sends_welcome()
    {
        var @event = new WalletOpenedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), "BDT");

        await FanOut().HandleAsync(@event, Context(@event, "wallet.opened.v1"), CancellationToken.None);

        var command = Assert.Single(_sent);
        Assert.Equal(NotificationTemplate.Welcome, command.Template);
        Assert.Equal(@event.CustomerId, command.CustomerId);
        Assert.Equal(@event.EventId, command.SourceEventId);
        Assert.Equal("wallet.opened.v1", command.SourceEventName);
        Assert.Equal("BDT", command.Data.Currency);
    }

    [Fact]
    public async Task Customer_rejected_sends_rejected()
    {
        var @event = new CustomerRejectedIntegrationEvent(Guid.NewGuid());

        await FanOut().HandleAsync(@event, Context(@event, "kyc.customer-rejected.v1"), CancellationToken.None);

        var command = Assert.Single(_sent);
        Assert.Equal(NotificationTemplate.KycRejected, command.Template);
        Assert.Equal(@event.CustomerId, command.CustomerId);
    }

    [Fact]
    public async Task Topped_up_sends_the_amount_and_the_balance()
    {
        var @event = new WalletToppedUpIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 50000, "BDT", 75000);

        await FanOut().HandleAsync(@event, Context(@event, "wallet.topped-up.v1"), CancellationToken.None);

        var command = Assert.Single(_sent);
        Assert.Equal(NotificationTemplate.ToppedUp, command.Template);
        Assert.Equal(new UseCases.Notifications.Templates.TemplateData(50000, "BDT", 75000, null, @event.TopUpId), command.Data);
    }

    [Fact]
    public async Task A_completed_transfer_notifies_the_sender_then_the_recipient()
    {
        var @event = new TransferCompletedIntegrationEvent(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 25000, "BDT");

        await FanOut().HandleAsync(@event, Context(@event, "wallet.transfer-completed.v1"), CancellationToken.None);

        Assert.Collection(_sent,
            sender =>
            {
                Assert.Equal(NotificationTemplate.TransferSent, sender.Template);
                Assert.Equal(@event.SenderCustomerId, sender.CustomerId);
                Assert.Equal(@event.TransferId, sender.Data.Reference);
            },
            recipient =>
            {
                Assert.Equal(NotificationTemplate.TransferReceived, recipient.Template);
                Assert.Equal(@event.RecipientCustomerId, recipient.CustomerId);
                Assert.Equal(25000, recipient.Data.Amount);
            });
        Assert.All(_sent, command => Assert.Equal(@event.EventId, command.SourceEventId));
    }

    [Fact]
    public async Task If_the_senders_email_fails_the_recipient_is_not_tried_yet()
    {
        _sender.Send(Arg.Is<SendNotificationCommand>(c => c.Template == NotificationTemplate.TransferSent), Arg.Any<CancellationToken>())
            .Returns<SendNotificationOutcome>(_ => throw new TimeoutException());
        var @event = new TransferCompletedIntegrationEvent(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 25000, "BDT");

        await Assert.ThrowsAsync<TimeoutException>(() =>
            FanOut().HandleAsync(@event, Context(@event, "wallet.transfer-completed.v1"), CancellationToken.None));

        Assert.DoesNotContain(_sent, command => command.Template == NotificationTemplate.TransferReceived);
    }

    [Fact]
    public async Task A_rejected_transfer_notifies_the_sender_with_the_reason()
    {
        var @event = new TransferRejectedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 25000, "BDT", "recipient-flagged");

        await FanOut().HandleAsync(@event, Context(@event, "wallet.transfer-rejected.v1"), CancellationToken.None);

        var command = Assert.Single(_sent);
        Assert.Equal(NotificationTemplate.TransferRejected, command.Template);
        Assert.Equal(@event.SenderCustomerId, command.CustomerId);
        Assert.Equal("recipient-flagged", command.Data.ReasonCode);
    }

    [Fact]
    public async Task Withdrawals_send_completed_or_failed()
    {
        var completed = new WithdrawalCompletedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 100000, "BDT");
        var failed = new WithdrawalFailedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 100000, "BDT", "bank-declined");

        await FanOut().HandleAsync(completed, Context(completed, "wallet.withdrawal-completed.v1"), CancellationToken.None);
        await FanOut().HandleAsync(failed, Context(failed, "wallet.withdrawal-failed.v1"), CancellationToken.None);

        Assert.Collection(_sent,
            c =>
            {
                Assert.Equal(NotificationTemplate.WithdrawalCompleted, c.Template);
                Assert.Equal(completed.CustomerId, c.CustomerId);
                Assert.Equal(completed.WithdrawalId, c.Data.Reference);
            },
            f =>
            {
                Assert.Equal(NotificationTemplate.WithdrawalFailed, f.Template);
                Assert.Equal(failed.CustomerId, f.CustomerId);
                Assert.Equal("bank-declined", f.Data.ReasonCode);
            });
    }

    [Fact]
    public async Task Every_message_is_keyed_by_its_business_fact_not_the_event_id()
    {
        var opened = new WalletOpenedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), "BDT");
        var toppedUp = new WalletToppedUpIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 50000, "BDT", 75000);
        var transfer = new TransferCompletedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, "BDT");
        var rejectedTransfer = new TransferRejectedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, "BDT", "x");
        var completed = new WithdrawalCompletedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, "BDT");
        var failed = new WithdrawalFailedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, "BDT", "x");

        await FanOut().HandleAsync(opened, Context(opened, "wallet.opened.v1"), CancellationToken.None);
        await FanOut().HandleAsync(toppedUp, Context(toppedUp, "wallet.topped-up.v1"), CancellationToken.None);
        await FanOut().HandleAsync(transfer, Context(transfer, "wallet.transfer-completed.v1"), CancellationToken.None);
        await FanOut().HandleAsync(rejectedTransfer, Context(rejectedTransfer, "wallet.transfer-rejected.v1"), CancellationToken.None);
        await FanOut().HandleAsync(completed, Context(completed, "wallet.withdrawal-completed.v1"), CancellationToken.None);
        await FanOut().HandleAsync(failed, Context(failed, "wallet.withdrawal-failed.v1"), CancellationToken.None);

        Assert.Equal(
            [
                $"Welcome:{opened.WalletId:D}",
                $"ToppedUp:{toppedUp.TopUpId:D}",
                $"TransferSent:{transfer.TransferId:D}",
                $"TransferReceived:{transfer.TransferId:D}",
                $"TransferRejected:{rejectedTransfer.TransferId:D}",
                $"WithdrawalCompleted:{completed.WithdrawalId:D}",
                $"WithdrawalFailed:{failed.WithdrawalId:D}",
            ],
            _sent.Select(KeyOf));
    }

    [Fact]
    public async Task The_same_fact_under_two_event_ids_gets_the_same_key()
    {
        var first = new TransferCompletedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, "BDT");
        var again = first with { EventId = Guid.CreateVersion7() };

        await FanOut().HandleAsync(first, Context(first, "wallet.transfer-completed.v1"), CancellationToken.None);
        await FanOut().HandleAsync(again, Context(again, "wallet.transfer-completed.v1"), CancellationToken.None);

        Assert.Equal(KeyOf(_sent[0]), KeyOf(_sent[2]));
        Assert.Equal(KeyOf(_sent[1]), KeyOf(_sent[3]));
        Assert.NotEqual(_sent[0].SourceEventId, _sent[2].SourceEventId);
    }

    [Fact]
    public async Task A_kyc_rejection_is_keyed_by_the_customer_and_when_it_happened()
    {
        var customerId = Guid.NewGuid();
        var at = new DateTime(2026, 12, 16, 9, 30, 0, DateTimeKind.Utc);
        var rejected = new CustomerRejectedIntegrationEvent(customerId) { OccurredOnUtc = at };
        var duplicate = rejected with { EventId = Guid.CreateVersion7() };
        var rejectedAgain = new CustomerRejectedIntegrationEvent(customerId) { OccurredOnUtc = at.AddDays(1) };

        foreach (var @event in new[] { rejected, duplicate, rejectedAgain })
        {
            await FanOut().HandleAsync(@event, Context(@event, "kyc.customer-rejected.v1"), CancellationToken.None);
        }

        Assert.Equal($"KycRejected:{customerId:D}:{at.Ticks}", KeyOf(_sent[0]));
        Assert.Equal(KeyOf(_sent[0]), KeyOf(_sent[1])); // the same rejection, published twice
        Assert.NotEqual(KeyOf(_sent[0]), KeyOf(_sent[2])); // rejected again later: a new message
    }
}
