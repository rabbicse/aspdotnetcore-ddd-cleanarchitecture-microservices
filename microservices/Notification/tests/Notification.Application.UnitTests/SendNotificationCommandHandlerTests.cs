using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Notification.Application.Abstractions.Email;
using Notification.Application.UnitTests.Support;
using Notification.Application.UseCases.Notifications.Commands;
using Notification.Application.UseCases.Notifications.Repositories;
using Notification.Application.UseCases.Notifications.Templates;
using Notification.Domain.Notifications;

namespace Notification.Application.UnitTests;

public class SendNotificationCommandHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 9, 30, 0, TimeSpan.Zero);
    private static readonly Guid EventId = Guid.Parse("0193c1a2-7f3e-7c41-9d0a-5b2e8f1c4a77");
    private static readonly Guid CustomerId = Guid.Parse("6b1d2c8e-0f4a-4c3e-9a51-2f7d1e0b9c44");

    private readonly INotificationRepository _notifications = Substitute.For<INotificationRepository>();
    private readonly IEmailSender _email = Substitute.For<IEmailSender>();
    private readonly FixedTimeProvider _clock = new(Now);

    private SendNotificationCommandHandler Handler() =>
        new(_notifications, _email, _clock, NullLogger<SendNotificationCommandHandler>.Instance);

    private static SendNotificationCommand TopUp() => new(
        EventId, "wallet.topped-up.v1", CustomerId, NotificationTemplate.ToppedUp,
        new TemplateData(50000, "BDT", Balance: 50000, Reference: Guid.NewGuid()));

    [Fact]
    public async Task A_new_notification_is_recorded_sent_and_marked_sent()
    {
        CustomerNotification? added = null;
        await _notifications.AddAsync(Arg.Do<CustomerNotification>(n => added = n), Arg.Any<CancellationToken>());

        var outcome = await Handler().Handle(TopUp(), CancellationToken.None);

        Assert.Equal(SendNotificationOutcome.Sent, outcome);
        Assert.NotNull(added);
        Assert.Equal(NotificationStatus.Sent, added.Status);
        Assert.Equal(1, added.Attempts);
        Assert.Equal(Now.UtcDateTime, added.SentOnUtc);
        Assert.Equal(EventId, added.SourceEventId);
        Assert.Equal("wallet.topped-up.v1", added.SourceEventName);
        await _email.Received(1).SendAsync(
            Arg.Is<EmailMessage>(m =>
                m.To == "customer-6b1d2c8e-0f4a-4c3e-9a51-2f7d1e0b9c44@wallet.example" &&
                m.Subject == "You added BDT 500.00 to your wallet" &&
                m.TextBody.Contains("BDT 500.00", StringComparison.Ordinal) &&
                m.HtmlBody.Contains("<p>", StringComparison.Ordinal)),
            Arg.Any<CancellationToken>());
        await _notifications.Received(1).UpdateAsync(added, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_notification_already_sent_is_not_sent_again()
    {
        var sent = CustomerNotification.Create(EventId, "wallet.topped-up.v1", CustomerId, NotificationTemplate.ToppedUp, Now);
        sent.RecordSent(Now);
        _notifications.FindAsync(EventId, CustomerId, NotificationTemplate.ToppedUp, Arg.Any<CancellationToken>()).Returns(sent);

        var outcome = await Handler().Handle(TopUp(), CancellationToken.None);

        Assert.Equal(SendNotificationOutcome.AlreadySent, outcome);
        await _email.DidNotReceiveWithAnyArgs().SendAsync(default!, default);
        await _notifications.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
        await _notifications.DidNotReceiveWithAnyArgs().UpdateAsync(default!, default);
    }

    [Fact]
    public async Task A_failed_send_is_recorded_and_rethrown_so_the_consumer_retries()
    {
        CustomerNotification? added = null;
        await _notifications.AddAsync(Arg.Do<CustomerNotification>(n => added = n), Arg.Any<CancellationToken>());
        _email.SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new TimeoutException("The SMTP server did not answer."));

        var thrown = await Assert.ThrowsAsync<TimeoutException>(() => Handler().Handle(TopUp(), CancellationToken.None));

        Assert.Equal("The SMTP server did not answer.", thrown.Message);
        Assert.NotNull(added);
        Assert.Equal(NotificationStatus.Failed, added.Status);
        Assert.Equal(1, added.Attempts);
        Assert.Equal("TimeoutException: The SMTP server did not answer.", added.LastError);
        Assert.Null(added.SentOnUtc);
        await _notifications.Received(1).UpdateAsync(added, CancellationToken.None);
    }

    [Fact]
    public async Task A_retry_sends_a_failed_notification_and_keeps_its_record()
    {
        var failed = CustomerNotification.Create(EventId, "wallet.topped-up.v1", CustomerId, NotificationTemplate.ToppedUp, Now);
        failed.RecordFailure("SmtpCommandException: 451 try again", Now);
        _notifications.FindAsync(EventId, CustomerId, NotificationTemplate.ToppedUp, Arg.Any<CancellationToken>()).Returns(failed);
        _clock.UtcNow = Now.AddSeconds(4);

        var outcome = await Handler().Handle(TopUp(), CancellationToken.None);

        Assert.Equal(SendNotificationOutcome.Sent, outcome);
        Assert.Equal(NotificationStatus.Sent, failed.Status);
        Assert.Equal(2, failed.Attempts);
        Assert.Equal(Now.AddSeconds(4).UtcDateTime, failed.SentOnUtc);
        Assert.Null(failed.LastError);
        await _notifications.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
        await _notifications.Received(1).UpdateAsync(failed, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Cancellation_is_not_recorded_as_a_failure()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        _email.SendAsync(Arg.Any<EmailMessage>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new OperationCanceledException(cancelled.Token));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Handler().Handle(TopUp(), cancelled.Token));

        await _notifications.DidNotReceiveWithAnyArgs().UpdateAsync(default!, default);
    }

    [Fact]
    public async Task A_template_that_cannot_render_fails_before_anything_is_recorded_or_sent()
    {
        var command = TopUp() with { Data = new TemplateData(Currency: "BDT") }; // no amount

        await Assert.ThrowsAsync<ArgumentException>(() => Handler().Handle(command, CancellationToken.None));

        await _notifications.DidNotReceiveWithAnyArgs().FindAsync(default, default, default, default);
        await _email.DidNotReceiveWithAnyArgs().SendAsync(default!, default);
    }
}
