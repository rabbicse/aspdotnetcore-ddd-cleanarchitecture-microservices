using KYC.Application.Abstractions.Idempotency;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace KYC.Write.Infrastructure.EfConfigurations;

/// <summary>
/// Maps <see cref="IdempotencyRecord"/> onto <c>idempotency_keys</c>. The (hashed, scoped) key is the primary key, so
/// two requests that store the same key at once cannot both commit; <c>created_on</c> is indexed for the cleanup.
/// </summary>
public sealed class IdempotencyRecordConfiguration : IEntityTypeConfiguration<IdempotencyRecord>
{
    /// <summary>SHA-256 in lowercase hex.</summary>
    public const int HashLength = 64;

    public const int OperationMaxLength = 64;

    public void Configure(EntityTypeBuilder<IdempotencyRecord> builder)
    {
        builder.ToTable("idempotency_keys");
        builder.HasKey(record => record.Key);
        builder.Property(record => record.Key).HasColumnName("key").HasMaxLength(HashLength).IsUnicode(false);
        builder.Property(record => record.Operation).HasColumnName("operation").HasMaxLength(OperationMaxLength).IsUnicode(false);
        builder.Property(record => record.RequestHash).HasColumnName("request_hash").HasMaxLength(HashLength).IsUnicode(false);
        builder.Property(record => record.StatusCode).HasColumnName("response_status");
        builder.Property(record => record.ResponseBody).HasColumnName("response_body");
        builder.Property(record => record.CreatedOn).HasColumnName("created_on");
        builder.HasIndex(record => record.CreatedOn).HasDatabaseName("ix_idempotency_keys_created_on");
    }
}
