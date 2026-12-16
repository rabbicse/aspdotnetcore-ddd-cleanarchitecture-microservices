using Mehedi.EventBus;
using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Notification.Application.IntegrationEvents.Consumed;
using Notification.Domain.Notifications;
using Notification.Infrastructure.IntegrationTests.Fixtures;

namespace Notification.Infrastructure.IntegrationTests;

/// <summary>
/// The consume path with real infrastructure: the dispatcher, the inbox and the notifications log on PostgreSQL (real
/// migrations), and MailKit sending to a real SMTP server (Mailpit).
/// </summary>
[Trait("Category", "Integration")]
public sealed class NotificationPipelineTests(PostgresFixture postgres, MailpitFixture mailpit)
    : IClassFixture<PostgresFixture>, IClassFixture<MailpitFixture>
{
    private static string AddressOf(Guid customerId) => $"customer-{customerId:D}@wallet.example";

    [Fact]
    public async Task A_top_up_is_emailed_through_smtp_and_recorded_as_sent()
    {
        await using var services = WorkerServices.Build(postgres.ConnectionString, mailpit.SmtpHost, mailpit.SmtpPortOnHost);
        var customerId = Guid.NewGuid();
        var @event = new WalletToppedUpIntegrationEvent(Guid.NewGuid(), customerId, Guid.NewGuid(), 123450, "BDT", 200000);

        Assert.Equal(DispatchOutcome.Handled, await DispatchAsync(services, "wallet.topped-up.v1", @event));

        var email = Assert.Single(await mailpit.MessagesToAsync(AddressOf(customerId)));
        Assert.Equal("You added BDT 1,234.50 to your wallet", email.Subject);
        Assert.Equal("no-reply@wallet.example", email.From.Address);
        Assert.Contains("Your balance is now BDT 2,000.00.", email.Text, StringComparison.Ordinal);
        Assert.Contains("<p>Your balance is now BDT 2,000.00.</p>", email.Html, StringComparison.Ordinal);
        Assert.Contains($"Reference: {@event.TopUpId:D}", email.Text, StringComparison.Ordinal);

        await using var context = postgres.CreateContext();
        var notification = await context.Notifications.SingleAsync(n => n.SourceEventId == @event.EventId);
        Assert.Equal(NotificationStatus.Sent, notification.Status);
        Assert.Equal(NotificationTemplate.ToppedUp, notification.Template);
        Assert.Equal(AddressOf(customerId), notification.Recipient);
        Assert.Equal(1, notification.Attempts);
        Assert.NotNull(notification.SentOnUtc);
        Assert.True(await context.Set<InboxMessage>().AnyAsync(m => m.EventId == @event.EventId && m.Consumer == "notification"));
    }

    [Fact]
    public async Task A_redelivered_event_is_emailed_once()
    {
        await using var services = WorkerServices.Build(postgres.ConnectionString, mailpit.SmtpHost, mailpit.SmtpPortOnHost);
        var customerId = Guid.NewGuid();
        var @event = new WalletOpenedIntegrationEvent(Guid.NewGuid(), customerId, "BDT");

        await DispatchAsync(services, "wallet.opened.v1", @event);
        await DispatchAsync(services, "wallet.opened.v1", @event);

        Assert.Single(await mailpit.MessagesToAsync(AddressOf(customerId)));
        await using var context = postgres.CreateContext();
        Assert.Equal(1, await context.Notifications.CountAsync(n => n.SourceEventId == @event.EventId));
    }

    [Fact]
    public async Task A_completed_transfer_emails_the_sender_and_the_recipient()
    {
        await using var services = WorkerServices.Build(postgres.ConnectionString, mailpit.SmtpHost, mailpit.SmtpPortOnHost);
        var sender = Guid.NewGuid();
        var recipient = Guid.NewGuid();
        var @event = new TransferCompletedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), sender, Guid.NewGuid(), recipient, 25000, "BDT");

        await DispatchAsync(services, "wallet.transfer-completed.v1", @event);

        Assert.Equal("You sent BDT 250.00", Assert.Single(await mailpit.MessagesToAsync(AddressOf(sender))).Subject);
        Assert.Equal("You received BDT 250.00", Assert.Single(await mailpit.MessagesToAsync(AddressOf(recipient))).Subject);
        await using var context = postgres.CreateContext();
        Assert.Equal(
            [NotificationTemplate.TransferSent, NotificationTemplate.TransferReceived],
            (await context.Notifications.Where(n => n.SourceEventId == @event.EventId).Select(n => n.Template).ToListAsync())
                .Order());
    }

    [Fact]
    public async Task A_failure_survives_the_inbox_rollback_and_the_retry_sends_once()
    {
        var customerId = Guid.NewGuid();
        var @event = new WithdrawalFailedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), customerId, 10000, "BDT", "bank-declined");

        // The mail server is down: the message fails and is not marked handled...
        await using (var down = WorkerServices.Build(postgres.ConnectionString, "127.0.0.1", WorkerServices.ClosedPort()))
        {
            await Assert.ThrowsAnyAsync<Exception>(() => DispatchAsync(down, "wallet.withdrawal-failed.v1", @event));
        }

        await using (var context = postgres.CreateContext())
        {
            // ...but the notifications log, committed on its own, keeps the failed attempt.
            var failed = await context.Notifications.SingleAsync(n => n.SourceEventId == @event.EventId);
            Assert.Equal(NotificationStatus.Failed, failed.Status);
            Assert.Equal(1, failed.Attempts);
            Assert.NotNull(failed.LastError);
            Assert.False(await context.Set<InboxMessage>().AnyAsync(m => m.EventId == @event.EventId));
        }

        // The consumer's retry, with the server back.
        await using (var up = WorkerServices.Build(postgres.ConnectionString, mailpit.SmtpHost, mailpit.SmtpPortOnHost))
        {
            Assert.Equal(DispatchOutcome.Handled, await DispatchAsync(up, "wallet.withdrawal-failed.v1", @event));
        }

        var email = Assert.Single(await mailpit.MessagesToAsync(AddressOf(customerId)));
        Assert.Contains("your bank declined the payment.", email.Text, StringComparison.Ordinal);
        await using (var context = postgres.CreateContext())
        {
            var sent = await context.Notifications.SingleAsync(n => n.SourceEventId == @event.EventId);
            Assert.Equal(NotificationStatus.Sent, sent.Status);
            Assert.Equal(2, sent.Attempts);
            Assert.Null(sent.LastError);
            Assert.True(await context.Set<InboxMessage>().AnyAsync(m => m.EventId == @event.EventId));
        }
    }

    private static async Task<DispatchOutcome> DispatchAsync(IServiceProvider services, string eventName, IntegrationEvent @event)
    {
        var serializer = services.GetRequiredService<IEventSerializer>();
        var message = new IncomingMessage(
            "wallet.events",
            @event.EventId.ToString(),
            serializer.Serialize(@event, @event.GetType()),
            new Dictionary<string, string> { [EventHeaders.EventName] = eventName });

        return await services.GetRequiredService<IMessageDispatcher>().DispatchAsync(message, "notification", CancellationToken.None);
    }
}
