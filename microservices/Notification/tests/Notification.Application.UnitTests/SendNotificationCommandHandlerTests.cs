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
    private static readonly Guid TopUpId = Guid.Parse("2f1e0c3a-7d4b-4c55-8e9a-0b1c2d3e4f50");
    private static readonly string Key = $"ToppedUp:{TopUpId:D}";

    private readonly INotificationRepository _notifications = Substitute.For<INotificationRepository>();
    private readonly IEmailSender _email = Substitute.For<IEmailSender>();
    private readonly FixedTimeProvider _clock = new(Now);

    private SendNotificationCommandHandler Handler() =>
        new(_notifications, _email, _clock, NullLogger<SendNotificationCommandHandler>.Instance);

    private static SendNotificationCommand TopUp() => new(
        Key, EventId, "wallet.topped-up.v1", CustomerId, NotificationTemplate.ToppedUp,
        new TemplateData(50000, "BDT", Balance: 50000, Reference: TopUpId));

    private static CustomerNotification Recorded() =>
        CustomerNotification.Create(Key, EventId, "wallet.topped-up.v1", CustomerId, NotificationTemplate.ToppedUp, Now);

    [Fact]
    public async Task A_new_notification_is_recorded_sending_then_sent_and_marked_sent()
    {
        CustomerNotification? added = null;
        NotificationStatus? statusWhenAdded = null;
        await _notifications.AddAsync(
            Arg.Do<CustomerNotification>(n => { added = n; statusWhenAdded = n.Status; }), Arg.Any<CancellationToken>());

        var outcome = await Handler().Handle(TopUp(), CancellationToken.None);

        Assert.Equal(SendNotificationOutcome.Sent, outcome);
        Assert.NotNull(added);
        Assert.Equal(NotificationStatus.Sent, added.Status);
        Assert.Equal(1, added.Attempts);
        Assert.Equal(Now.UtcDateTime, added.SentOnUtc);
        Assert.Equal(NotificationStatus.Sending, statusWhenAdded); // committed before the SMTP call
        Assert.Equal(Key, added.DeduplicationKey);
        Assert.Equal(EventId, added.SourceEventId);
        Assert.Equal("wallet.topped-up.v1", added.SourceEventName);
        await _email.Received(1).SendAsync(
            Arg.Is<EmailMessage>(m =>
                m.To == "customer-6b1d2c8e-0f4a-4c3e-9a51-2f7d1e0b9c44@wallet.example" &&
                m.Subject == "You added BDT 500.00 to your wallet" &&
                m.TextBody.Contains("BDT 500.00", StringComparison.Ordinal) &&
                m.HtmlBody.Contains("<p>", StringComparison.Ordinal) &&
                m.MessageId == added.MessageId),
            Arg.Any<CancellationToken>());
        await _notifications.Received(1).UpdateAsync(added, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_notification_already_sent_is_not_sent_again()
    {
        var sent = Recorded();
        sent.BeginAttempt(Now);
        sent.RecordSent(Now);
        _notifications.FindAsync(Key, Arg.Any<CancellationToken>()).Returns(sent);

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
        var failed = Recorded();
        failed.BeginAttempt(Now);
        failed.RecordFailure("SmtpCommandException: 451 try again", Now);
        _notifications.FindAsync(Key, Arg.Any<CancellationToken>()).Returns(failed);
        _clock.UtcNow = Now.AddSeconds(4);

        var outcome = await Handler().Handle(TopUp(), CancellationToken.None);

        Assert.Equal(SendNotificationOutcome.Sent, outcome);
        Assert.Equal(NotificationStatus.Sent, failed.Status);
        Assert.Equal(2, failed.Attempts);
        Assert.Equal(Now.AddSeconds(4).UtcDateTime, failed.SentOnUtc);
        Assert.Null(failed.LastError);
        await _notifications.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
        await _notifications.Received(2).UpdateAsync(failed, Arg.Any<CancellationToken>()); // Sending, then Sent
    }

    [Fact]
    public async Task The_same_fact_under_a_new_event_id_is_not_sent_again()
    {
        var sent = Recorded();
        sent.BeginAttempt(Now);
        sent.RecordSent(Now);
        _notifications.FindAsync(Key, Arg.Any<CancellationToken>()).Returns(sent);

        var outcome = await Handler().Handle(TopUp() with { SourceEventId = Guid.CreateVersion7() }, CancellationToken.None);

        Assert.Equal(SendNotificationOutcome.AlreadySent, outcome);
        await _email.DidNotReceiveWithAnyArgs().SendAsync(default!, default);
    }

    [Fact]
    public async Task An_attempt_that_never_finished_is_sent_again_with_the_same_message_id()
    {
        // The previous attempt was recorded Sending, then the process died: the outcome is unknown.
        var uncertain = Recorded();
        uncertain.BeginAttempt(Now);
        _notifications.FindAsync(Key, Arg.Any<CancellationToken>()).Returns(uncertain);
        _clock.UtcNow = Now.AddMinutes(1);

        var outcome = await Handler().Handle(TopUp(), CancellationToken.None);

        Assert.Equal(SendNotificationOutcome.Sent, outcome); // at least once
        Assert.Equal(NotificationStatus.Sent, uncertain.Status);
        Assert.Equal(2, uncertain.Attempts);
        await _email.Received(1).SendAsync(
            Arg.Is<EmailMessage>(m => m.MessageId == uncertain.MessageId), Arg.Any<CancellationToken>());
        await _notifications.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
    }

    [Fact]
    public async Task A_crash_after_the_send_leaves_the_notification_sending()
    {
        CustomerNotification? added = null;
        await _notifications.AddAsync(Arg.Do<CustomerNotification>(n => added = n), Arg.Any<CancellationToken>());
        // The mail server accepted the message; recording Sent fails (the database or the process is gone).
        _notifications.UpdateAsync(Arg.Any<CustomerNotification>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("connection lost"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Handler().Handle(TopUp(), CancellationToken.None));

        await _email.ReceivedWithAnyArgs(1).SendAsync(default!, default);
        Assert.NotNull(added); // committed as Sending before the send: the retry will know the outcome is uncertain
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

        await _notifications.DidNotReceiveWithAnyArgs().FindAsync(default!, default);
        await _email.DidNotReceiveWithAnyArgs().SendAsync(default!, default);
    }
}
