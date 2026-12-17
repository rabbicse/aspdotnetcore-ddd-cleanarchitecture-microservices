using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Notification.Application.IntegrationEvents.Consumed;
using Notification.Domain.Notifications;
using Notification.Infrastructure.Persistence;

namespace Notification.Worker.Tests;

/// <summary>
/// The worker's whole consume path except Kafka: the dispatcher, the inbox (SQLite), the fan-out, the send use case,
/// with fakes for SMTP and the notifications log.
/// </summary>
public class NotificationFlowTests(NotificationWorkerFactory factory) : IClassFixture<NotificationWorkerFactory>
{
    private static string AddressOf(Guid customerId) => $"customer-{customerId:D}@wallet.example";

    [Fact]
    public async Task Wallet_opened_sends_welcome_to_the_customers_synthetic_address()
    {
        var customerId = Guid.NewGuid();
        var @event = new WalletOpenedIntegrationEvent(Guid.NewGuid(), customerId, "BDT");

        Assert.Equal(DispatchOutcome.Handled, await DispatchAsync("wallet.opened.v1", @event));

        var email = Assert.Single(factory.Email.SentTo(AddressOf(customerId)));
        Assert.Equal("Welcome: your wallet is open", email.Subject);
        var notification = Assert.Single(factory.Notifications.All, n => n.SourceEventId == @event.EventId);
        Assert.Equal(NotificationStatus.Sent, notification.Status);
        Assert.Equal("wallet.opened.v1", notification.SourceEventName);
    }

    [Fact]
    public async Task Customer_rejected_from_kyc_sends_rejected()
    {
        var customerId = Guid.NewGuid();

        await DispatchAsync("kyc.customer-rejected.v1", new CustomerRejectedIntegrationEvent(customerId), "kyc.customers");

        Assert.Equal("We could not verify your identity", Assert.Single(factory.Email.SentTo(AddressOf(customerId))).Subject);
    }

    [Fact]
    public async Task A_completed_transfer_emails_both_customers()
    {
        var sender = Guid.NewGuid();
        var recipient = Guid.NewGuid();

        await DispatchAsync("wallet.transfer-completed.v1",
            new TransferCompletedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), sender, Guid.NewGuid(), recipient, 25000, "BDT"));

        Assert.Equal("You sent BDT 250.00", Assert.Single(factory.Email.SentTo(AddressOf(sender))).Subject);
        Assert.Equal("You received BDT 250.00", Assert.Single(factory.Email.SentTo(AddressOf(recipient))).Subject);
    }

    [Fact]
    public async Task Every_wallet_event_sends_its_email()
    {
        var customer = Guid.NewGuid();

        await DispatchAsync("wallet.topped-up.v1",
            new WalletToppedUpIntegrationEvent(Guid.NewGuid(), customer, Guid.NewGuid(), 50000, "BDT", 50000));
        await DispatchAsync("wallet.transfer-rejected.v1",
            new TransferRejectedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), customer, 900000, "BDT", "amount-over-limit"));
        await DispatchAsync("wallet.withdrawal-completed.v1",
            new WithdrawalCompletedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), customer, 10000, "BDT"));
        await DispatchAsync("wallet.withdrawal-failed.v1",
            new WithdrawalFailedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), customer, 10000, "BDT", "bank-declined"));

        Assert.Equal(
            [
                "You added BDT 500.00 to your wallet",
                "Your transfer of BDT 9,000.00 was not sent",
                "Your withdrawal of BDT 100.00 was paid out",
                "Your withdrawal of BDT 100.00 failed",
            ],
            factory.Email.SentTo(AddressOf(customer)).Select(email => email.Subject));
    }

    [Fact]
    public async Task A_redelivered_event_is_not_sent_twice()
    {
        var customerId = Guid.NewGuid();
        var @event = new WalletToppedUpIntegrationEvent(Guid.NewGuid(), customerId, Guid.NewGuid(), 100, "BDT", 100);

        await DispatchAsync("wallet.topped-up.v1", @event);
        await DispatchAsync("wallet.topped-up.v1", @event); // skipped by the inbox

        Assert.Single(factory.Email.SentTo(AddressOf(customerId)));
        Assert.Single(await InboxRowsAsync(@event.EventId));
    }

    [Fact]
    public async Task The_same_fact_published_again_under_a_new_event_id_is_not_sent_twice()
    {
        var sender = Guid.NewGuid();
        var recipient = Guid.NewGuid();
        var @event = new TransferCompletedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), sender, Guid.NewGuid(), recipient, 25000, "BDT");
        var duplicate = @event with { EventId = Guid.CreateVersion7() };

        await DispatchAsync("wallet.transfer-completed.v1", @event);
        Assert.Equal(DispatchOutcome.Handled, await DispatchAsync("wallet.transfer-completed.v1", duplicate)); // passes the inbox

        Assert.Single(factory.Email.SentTo(AddressOf(sender)));
        Assert.Single(factory.Email.SentTo(AddressOf(recipient)));
        Assert.Single(await InboxRowsAsync(duplicate.EventId)); // handled (acknowledged), not re-sent
        Assert.Equal(2, factory.Notifications.All.Count(n => n.DeduplicationKey.EndsWith(@event.TransferId.ToString("D"), StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Every_attempt_of_a_message_carries_the_same_message_id()
    {
        var customerId = Guid.NewGuid();
        factory.Email.FailFor(AddressOf(customerId));
        var @event = new WalletOpenedIntegrationEvent(Guid.NewGuid(), customerId, "BDT");

        await Assert.ThrowsAsync<IOException>(() => DispatchAsync("wallet.opened.v1", @event));
        await DispatchAsync("wallet.opened.v1", @event);

        var notification = Assert.Single(factory.Notifications.All, n => n.CustomerId == customerId);
        Assert.Equal(notification.MessageId, Assert.Single(factory.Email.SentTo(AddressOf(customerId))).MessageId);
    }

    [Fact]
    public async Task A_failed_send_fails_the_message_so_the_consumer_retries_it()
    {
        var customerId = Guid.NewGuid();
        factory.Email.FailFor(AddressOf(customerId));
        var @event = new WithdrawalCompletedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), customerId, 10000, "BDT");

        await Assert.ThrowsAsync<IOException>(() => DispatchAsync("wallet.withdrawal-completed.v1", @event));

        Assert.Empty(factory.Email.SentTo(AddressOf(customerId)));
        Assert.Empty(await InboxRowsAsync(@event.EventId)); // not marked handled: the retry will run it again
        var failed = Assert.Single(factory.Notifications.All, n => n.SourceEventId == @event.EventId);
        Assert.Equal(NotificationStatus.Failed, failed.Status);

        // The consumer's retry.
        Assert.Equal(DispatchOutcome.Handled, await DispatchAsync("wallet.withdrawal-completed.v1", @event));

        Assert.Single(factory.Email.SentTo(AddressOf(customerId)));
        Assert.Equal(NotificationStatus.Sent, failed.Status);
        Assert.Equal(2, failed.Attempts);
        Assert.Single(await InboxRowsAsync(@event.EventId));
    }

    [Fact]
    public async Task A_retry_after_the_recipients_email_failed_does_not_email_the_sender_again()
    {
        var sender = Guid.NewGuid();
        var recipient = Guid.NewGuid();
        factory.Email.FailFor(AddressOf(recipient));
        var @event = new TransferCompletedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), sender, Guid.NewGuid(), recipient, 25000, "BDT");

        await Assert.ThrowsAsync<IOException>(() => DispatchAsync("wallet.transfer-completed.v1", @event));
        await DispatchAsync("wallet.transfer-completed.v1", @event);

        Assert.Single(factory.Email.SentTo(AddressOf(sender)));
        Assert.Single(factory.Email.SentTo(AddressOf(recipient)));
    }

    private async Task<DispatchOutcome> DispatchAsync(string eventName, IntegrationEvent @event, string topic = "wallet.events")
    {
        var serializer = factory.Services.GetRequiredService<IEventSerializer>();
        var message = new IncomingMessage(
            topic,
            @event.EventId.ToString(),
            serializer.Serialize(@event, @event.GetType()),
            new Dictionary<string, string> { [EventHeaders.EventName] = eventName });

        return await factory.Services.GetRequiredService<IMessageDispatcher>()
            .DispatchAsync(message, "notification", CancellationToken.None);
    }

    private async Task<List<InboxMessage>> InboxRowsAsync(Guid eventId)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<NotificationDbContext>()
            .Set<InboxMessage>().Where(m => m.EventId == eventId).ToListAsync();
    }
}
