using Notification.Domain.Notifications;
using Notification.Domain.SeedWork;

namespace Notification.Domain.UnitTests;

public class DeduplicationKeyTests
{
    [Fact]
    public void The_key_is_the_template_and_the_business_fact()
    {
        var key = DeduplicationKey.Create(NotificationTemplate.TransferSent, "abc");

        Assert.Equal("TransferSent:abc", key.Value);
        Assert.Equal((NotificationTemplate.TransferSent, "abc"), (key.Template, key.Reference));
        Assert.Equal(key, DeduplicationKey.Create(NotificationTemplate.TransferSent, "abc"));
        Assert.NotEqual(key, DeduplicationKey.Create(NotificationTemplate.TransferReceived, "abc"));
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("")]
    public void A_key_needs_a_reference(string reference) =>
        Assert.Throws<DomainException>(() => DeduplicationKey.Create(NotificationTemplate.Welcome, reference));

    [Fact]
    public void A_key_needs_a_known_template_and_a_reference_that_fits()
    {
        Assert.Throws<DomainException>(() => DeduplicationKey.Create((NotificationTemplate)99, "abc"));
        Assert.Throws<DomainException>(() =>
            DeduplicationKey.Create(NotificationTemplate.Welcome, new string('r', DeduplicationKey.MaxReferenceLength + 1)));
    }

    [Fact]
    public void The_longest_reference_fits_the_column_with_every_template()
    {
        var reference = new string('r', DeduplicationKey.MaxReferenceLength);

        Assert.All(Enum.GetValues<NotificationTemplate>(), template =>
            Assert.True(DeduplicationKey.Create(template, reference).Value.Length <= DeduplicationKey.MaxLength));
    }

    [Fact]
    public void A_stored_key_reads_back_as_the_same_key()
    {
        var rejection = DeduplicationKey.Create(NotificationTemplate.KycRejected, "6b1d2c8e-0f4a-4c3e-9a51-2f7d1e0b9c44:638700000000000000");

        var restored = DeduplicationKey.Restore(rejection.Value);

        Assert.Equal(rejection, restored); // the reference keeps its own ':'
        Assert.Equal(NotificationTemplate.Welcome, DeduplicationKey.Restore("Welcome:event:a:b").Template); // rows from before the business key
        Assert.Throws<InvalidOperationException>(() => DeduplicationKey.Restore("Nope:abc"));
    }
}
