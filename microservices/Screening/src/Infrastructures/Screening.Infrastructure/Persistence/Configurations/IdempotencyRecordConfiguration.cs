using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Screening.Application.Idempotency;

namespace Screening.Infrastructure.Persistence.Configurations;

/// <summary>Table <c>idempotency_keys</c>: one row per scoped <c>Idempotency-Key</c> (docs/idempotency.md), as in Wallet.</summary>
internal sealed class IdempotencyRecordConfiguration : IEntityTypeConfiguration<IdempotencyRecord>
{
    public void Configure(EntityTypeBuilder<IdempotencyRecord> builder)
    {
        builder.ToTable("idempotency_keys");

        builder.HasKey(record => record.Key);
        builder.Property(record => record.Key).HasColumnName("key").HasMaxLength(400);
        builder.Property(record => record.RequestHash).HasColumnName("request_hash").HasMaxLength(64).IsRequired();
        builder.Property(record => record.ResourceId).HasColumnName("resource_id");
        builder.Property(record => record.StatusCode).HasColumnName("status_code");
        builder.Property(record => record.ResponseBody).HasColumnName("response_body");
        builder.Property(record => record.CreatedOnUtc).HasColumnName("created_on_utc").IsRequired();
        builder.Property(record => record.ExpiresOnUtc).HasColumnName("expires_on_utc").IsRequired();
        builder.Ignore(record => record.IsCompleted);

        // The cleanup deletes the oldest expired keys first.
        builder.HasIndex(record => record.ExpiresOnUtc).HasDatabaseName("ix_idempotency_keys_expires_on_utc");
    }
}
