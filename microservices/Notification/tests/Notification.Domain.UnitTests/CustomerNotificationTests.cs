using Notification.Domain.Notifications;
using Notification.Domain.SeedWork;

namespace Notification.Domain.UnitTests;

public class CustomerNotificationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 9, 30, 0, TimeSpan.Zero);
    private static readonly Guid EventId = Guid.Parse("0193c1a2-7f3e-7c41-9d0a-5b2e8f1c4a77");
    private static readonly Guid CustomerId = Guid.Parse("6B1D2C8E-0F4A-4C3E-9A51-2F7D1E0B9C44");
    private static readonly DeduplicationKey Key =
        DeduplicationKey.Create(NotificationTemplate.Welcome, "2f1e0c3a-7d4b-4c55-8e9a-0b1c2d3e4f50");

    private static CustomerNotification Create() =>
        CustomerNotification.Create(Key, EventId, "wallet.opened.v1", CustomerId, Now);

    [Fact]
    public void A_new_notification_is_pending_by_email_to_the_customers_synthetic_address()
    {
        var notification = Create();

        Assert.NotEqual(Guid.Empty, notification.Id);
        Assert.Equal(7, notification.Id.Version);
        Assert.Equal(Key, notification.DeduplicationKey);
        Assert.Equal(EventId, notification.SourceEventId);
        Assert.Equal("wallet.opened.v1", notification.SourceEventName);
        Assert.Equal(CustomerId, notification.CustomerId);
        Assert.Equal(NotificationTemplate.Welcome, notification.Template);
        Assert.Equal(NotificationChannel.Email, notification.Channel);
        Assert.Equal("customer-6b1d2c8e-0f4a-4c3e-9a51-2f7d1e0b9c44@wallet.example", notification.Recipient);
        Assert.Equal(NotificationStatus.Pending, notification.Status);
        Assert.Equal(0, notification.Attempts);
        Assert.Equal(Now.UtcDateTime, notification.CreatedOnUtc);
        Assert.Equal(DateTimeKind.Utc, notification.CreatedOnUtc.Kind);
        Assert.Null(notification.SentOnUtc);
        Assert.Null(notification.LastAttemptOnUtc);
        Assert.Equal(0, notification.Version);
    }

    [Fact]
    public void The_template_is_the_one_of_the_key()
    {
        var key = DeduplicationKey.Create(NotificationTemplate.TransferReceived, "abc");

        var notification = CustomerNotification.Create(key, EventId, "wallet.transfer-completed.v1", CustomerId, Now);

        Assert.Equal(NotificationTemplate.TransferReceived, notification.Template);
        Assert.Equal("TransferReceived:abc", notification.DeduplicationKey.Value);
    }

    [Fact]
    public void The_address_is_derived_from_the_id_only() =>
        Assert.Equal(
            "customer-00000000-0000-0000-0000-000000000001@wallet.example",
            CustomerNotification.EmailAddressFor(Guid.Parse("00000000-0000-0000-0000-000000000001")));

    [Fact]
    public void The_message_id_is_stable_and_derived_from_the_notification()
    {
        var notification = Create();

        Assert.Equal($"notification-{notification.Id:N}@wallet.example", notification.MessageId);
        notification.TryBeginAttempt(Now);
        Assert.Equal($"notification-{notification.Id:N}@wallet.example", notification.MessageId);
    }

    [Fact]
    public void An_attempt_is_recorded_sending_before_it_is_marked_sent()
    {
        var notification = Create();

        Assert.Equal(AttemptStart.Started, notification.TryBeginAttempt(Now.AddSeconds(1)));

        Assert.Equal(NotificationStatus.Sending, notification.Status);
        Assert.Equal(1, notification.Attempts);
        Assert.Equal(Now.AddSeconds(1).UtcDateTime, notification.LastAttemptOnUtc);

        notification.RecordSent(Now.AddSeconds(2));

        Assert.Equal(NotificationStatus.Sent, notification.Status);
        Assert.Equal(1, notification.Attempts);
        Assert.Equal(Now.AddSeconds(2).UtcDateTime, notification.SentOnUtc);
    }

    [Fact]
    public void Every_change_moves_the_version_on()
    {
        var notification = Create();

        notification.TryBeginAttempt(Now);
        Assert.Equal(1, notification.Version);
        notification.RecordFailure("SmtpCommandException: 451 try later", Now);
        Assert.Equal(2, notification.Version);
        notification.TryBeginAttempt(Now);
        notification.RecordSent(Now);
        Assert.Equal(4, notification.Version);
    }

    [Fact]
    public void Failures_are_counted_until_a_send_succeeds()
    {
        var notification = Create();

        notification.TryBeginAttempt(Now.AddSeconds(1));
        notification.RecordFailure("SmtpCommandException: 451 try later", Now.AddSeconds(1));
        Assert.Equal(AttemptStart.Started, notification.TryBeginAttempt(Now.AddSeconds(3)));
        notification.RecordFailure("TimeoutException: no answer", Now.AddSeconds(3));

        Assert.Equal(NotificationStatus.Failed, notification.Status);
        Assert.Equal(2, notification.Attempts);
        Assert.Equal("TimeoutException: no answer", notification.LastError);
        Assert.Equal(Now.AddSeconds(3).UtcDateTime, notification.LastAttemptOnUtc);

        notification.TryBeginAttempt(Now.AddSeconds(7));
        notification.RecordSent(Now.AddSeconds(7));

        Assert.Equal(NotificationStatus.Sent, notification.Status);
        Assert.Equal(3, notification.Attempts);
        Assert.Null(notification.LastError);
    }

    [Fact]
    public void An_attempt_that_never_finished_is_reported_as_uncertain()
    {
        var notification = Create();
        notification.TryBeginAttempt(Now);
        // The process died here: still Sending.

        Assert.Equal(AttemptStart.Resending, notification.TryBeginAttempt(Now.AddSeconds(5)));

        Assert.Equal(NotificationStatus.Sending, notification.Status);
        Assert.Equal(2, notification.Attempts);
    }

    [Fact]
    public void A_long_error_is_truncated()
    {
        var notification = Create();
        notification.TryBeginAttempt(Now);

        notification.RecordFailure(new string('x', 5000), Now);

        Assert.Equal(CustomerNotification.MaxErrorLength, notification.LastError!.Length);
    }

    [Fact]
    public void An_outcome_needs_an_attempt()
    {
        var notification = Create();

        Assert.Throws<DomainException>(() => notification.RecordSent(Now));
        Assert.Throws<DomainException>(() => notification.RecordFailure("no attempt", Now));
    }

    [Fact]
    public void A_send_that_went_out_is_confirmed_whatever_another_worker_recorded_meanwhile()
    {
        var resent = Create();
        resent.TryBeginAttempt(Now);
        resent.TryBeginAttempt(Now.AddSeconds(5)); // another worker began a resend
        var failed = Create();
        failed.TryBeginAttempt(Now);
        failed.RecordFailure("SmtpCommandException: 451 try again", Now); // the other worker's resend failed

        Assert.True(resent.ConfirmSent(Now.AddSeconds(6)));
        Assert.True(failed.ConfirmSent(Now.AddSeconds(6)));

        Assert.Equal(NotificationStatus.Sent, resent.Status);
        Assert.Equal(NotificationStatus.Sent, failed.Status);
        Assert.Null(failed.LastError);
        var version = failed.Version;
        Assert.False(failed.ConfirmSent(Now.AddSeconds(7))); // already sent: nothing changes
        Assert.Equal(version, failed.Version);
        Assert.Throws<DomainException>(() => Create().ConfirmSent(Now)); // never attempted
    }

    [Fact]
    public void A_sent_notification_needs_no_attempt_and_cannot_be_sent_or_fail_again()
    {
        var notification = Create();
        notification.TryBeginAttempt(Now);
        notification.RecordSent(Now);
        var version = notification.Version;

        Assert.Equal(AttemptStart.NotNeeded, notification.TryBeginAttempt(Now.AddSeconds(1)));

        Assert.Equal(NotificationStatus.Sent, notification.Status);
        Assert.Equal(1, notification.Attempts);
        Assert.Equal(version, notification.Version); // nothing changed
        Assert.Throws<DomainException>(() => notification.RecordSent(Now));
        Assert.Throws<DomainException>(() => notification.RecordFailure("late", Now));
    }

    [Fact]
    public void It_needs_a_key_an_event_a_customer_and_an_event_name()
    {
        Assert.Throws<DomainException>(() =>
            CustomerNotification.Create(null!, EventId, "wallet.opened.v1", CustomerId, Now));
        Assert.Throws<DomainException>(() =>
            CustomerNotification.Create(Key, Guid.Empty, "wallet.opened.v1", CustomerId, Now));
        Assert.Throws<DomainException>(() =>
            CustomerNotification.Create(Key, EventId, "wallet.opened.v1", Guid.Empty, Now));
        Assert.Throws<DomainException>(() =>
            CustomerNotification.Create(Key, EventId, " ", CustomerId, Now));
        Assert.Throws<DomainException>(() =>
            CustomerNotification.Create(Key, EventId, new string('a', 201), CustomerId, Now));
    }
}
