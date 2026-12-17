using Notification.Domain.Notifications;
using Notification.Domain.SeedWork;

namespace Notification.Domain.UnitTests;

public class CustomerNotificationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 9, 30, 0, TimeSpan.Zero);
    private static readonly Guid EventId = Guid.Parse("0193c1a2-7f3e-7c41-9d0a-5b2e8f1c4a77");
    private static readonly Guid CustomerId = Guid.Parse("6B1D2C8E-0F4A-4C3E-9A51-2F7D1E0B9C44");

    private static CustomerNotification Create() =>
        CustomerNotification.Create(EventId, "wallet.opened.v1", CustomerId, NotificationTemplate.Welcome, Now);

    [Fact]
    public void A_new_notification_is_pending_by_email_to_the_customers_synthetic_address()
    {
        var notification = Create();

        Assert.NotEqual(Guid.Empty, notification.Id);
        Assert.Equal(7, notification.Id.Version);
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
    }

    [Fact]
    public void The_address_is_derived_from_the_id_only() =>
        Assert.Equal(
            "customer-00000000-0000-0000-0000-000000000001@wallet.example",
            CustomerNotification.EmailAddressFor(Guid.Parse("00000000-0000-0000-0000-000000000001")));

    [Fact]
    public void Sending_marks_it_sent_and_counts_the_attempt()
    {
        var notification = Create();

        notification.RecordSent(Now.AddSeconds(1));

        Assert.Equal(NotificationStatus.Sent, notification.Status);
        Assert.Equal(1, notification.Attempts);
        Assert.Equal(Now.AddSeconds(1).UtcDateTime, notification.SentOnUtc);
        Assert.Equal(Now.AddSeconds(1).UtcDateTime, notification.LastAttemptOnUtc);
    }

    [Fact]
    public void Failures_are_counted_until_a_send_succeeds()
    {
        var notification = Create();

        notification.RecordFailure("SmtpCommandException: 451 try later", Now.AddSeconds(1));
        notification.RecordFailure("TimeoutException: no answer", Now.AddSeconds(3));

        Assert.Equal(NotificationStatus.Failed, notification.Status);
        Assert.Equal(2, notification.Attempts);
        Assert.Equal("TimeoutException: no answer", notification.LastError);
        Assert.Equal(Now.AddSeconds(3).UtcDateTime, notification.LastAttemptOnUtc);

        notification.RecordSent(Now.AddSeconds(7));

        Assert.Equal(NotificationStatus.Sent, notification.Status);
        Assert.Equal(3, notification.Attempts);
        Assert.Null(notification.LastError);
    }

    [Fact]
    public void A_long_error_is_truncated()
    {
        var notification = Create();

        notification.RecordFailure(new string('x', 5000), Now);

        Assert.Equal(CustomerNotification.MaxErrorLength, notification.LastError!.Length);
    }

    [Fact]
    public void A_sent_notification_cannot_be_sent_or_fail_again()
    {
        var notification = Create();
        notification.RecordSent(Now);

        Assert.Throws<DomainException>(() => notification.RecordSent(Now));
        Assert.Throws<DomainException>(() => notification.RecordFailure("late", Now));
        Assert.Equal(1, notification.Attempts);
    }

    [Fact]
    public void It_needs_an_event_a_customer_an_event_name_and_a_known_template()
    {
        Assert.Throws<DomainException>(() =>
            CustomerNotification.Create(Guid.Empty, "wallet.opened.v1", CustomerId, NotificationTemplate.Welcome, Now));
        Assert.Throws<DomainException>(() =>
            CustomerNotification.Create(EventId, "wallet.opened.v1", Guid.Empty, NotificationTemplate.Welcome, Now));
        Assert.Throws<DomainException>(() =>
            CustomerNotification.Create(EventId, " ", CustomerId, NotificationTemplate.Welcome, Now));
        Assert.Throws<DomainException>(() =>
            CustomerNotification.Create(EventId, new string('a', 201), CustomerId, NotificationTemplate.Welcome, Now));
        Assert.Throws<DomainException>(() =>
            CustomerNotification.Create(EventId, "wallet.opened.v1", CustomerId, (NotificationTemplate)99, Now));
    }
}
