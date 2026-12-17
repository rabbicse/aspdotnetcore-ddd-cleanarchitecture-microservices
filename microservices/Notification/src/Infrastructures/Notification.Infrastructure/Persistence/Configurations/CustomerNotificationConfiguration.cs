using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Notification.Domain.Notifications;

namespace Notification.Infrastructure.Persistence.Configurations;

/// <summary>
/// Table <c>notifications</c>: the notifications log. One row per <c>DeduplicationKey</c> (template and business fact),
/// enforced by a unique index, so neither two consumers racing on one event nor the same fact published under two event
/// ids can record (and send) the same message twice.
/// </summary>
internal sealed class CustomerNotificationConfiguration : IEntityTypeConfiguration<CustomerNotification>
{
    public const string TableName = "notifications";

    public void Configure(EntityTypeBuilder<CustomerNotification> builder)
    {
        builder.ToTable(TableName);
        builder.HasKey(notification => notification.Id);
        builder.Property(notification => notification.Id).ValueGeneratedNever();

        builder.Property(notification => notification.DeduplicationKey).HasMaxLength(CustomerNotification.MaxDeduplicationKeyLength).IsRequired();
        builder.Property(notification => notification.SourceEventName).HasMaxLength(CustomerNotification.MaxEventNameLength).IsRequired();
        builder.Property(notification => notification.Template).HasConversion<string>().HasMaxLength(50);
        builder.Property(notification => notification.Channel).HasConversion<string>().HasMaxLength(20);
        builder.Property(notification => notification.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(notification => notification.Recipient).HasMaxLength(CustomerNotification.MaxRecipientLength).IsRequired();
        builder.Property(notification => notification.LastError).HasMaxLength(CustomerNotification.MaxErrorLength);

        builder.HasIndex(notification => notification.DeduplicationKey).IsUnique();
        builder.HasIndex(notification => notification.SourceEventId);
        builder.HasIndex(notification => new { notification.CustomerId, notification.CreatedOnUtc });

        builder.Ignore(notification => notification.DomainEvents);
        builder.Ignore(notification => notification.MessageId);
    }
}
