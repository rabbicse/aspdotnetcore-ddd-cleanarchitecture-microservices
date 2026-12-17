using KYC.Application.Abstractions.Jobs;
using Microsoft.EntityFrameworkCore;

namespace KYC.BackgroundJobs.Infrastructure.Persistence;

/// <summary>
/// The job store's EF Core model: one table, <c>jobs.jobs</c>, with snake_case columns so the hand-written claim SQL in
/// <see cref="PostgresJobStore"/> stays readable. Migrations live in this project (history table <c>jobs.__ef_migrations_history</c>).
/// </summary>
public sealed class JobsDbContext(DbContextOptions<JobsDbContext> options) : DbContext(options)
{
    public const string Schema = "jobs";
    public const string MigrationsHistoryTable = "__ef_migrations_history";

    public DbSet<JobRecord> Jobs => Set<JobRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<JobRecord>(job =>
        {
            job.ToTable("jobs", table =>
            {
                table.HasCheckConstraint("ck_jobs_attempts", "attempts >= 0 AND max_attempts >= 1");
                table.HasCheckConstraint(
                    "ck_jobs_status", "status IN ('Queued', 'Running', 'Succeeded', 'Failed', 'Cancelled')");
            });

            job.HasKey(j => j.Id).HasName("pk_jobs");

            job.Property(j => j.Id).HasColumnName("id").ValueGeneratedNever();
            job.Property(j => j.Kind).HasColumnName("kind").HasMaxLength(JobHandlerDescriptor.JobKindMaxLength).IsRequired();
            job.Property(j => j.Payload).HasColumnName("payload").HasColumnType("jsonb").IsRequired();
            job.Property(j => j.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(16).IsRequired();
            job.Property(j => j.Attempts).HasColumnName("attempts");
            job.Property(j => j.MaxAttempts).HasColumnName("max_attempts");
            job.Property(j => j.NextAttemptAt).HasColumnName("next_attempt_at");
            job.Property(j => j.LockedBy).HasColumnName("locked_by").HasMaxLength(200);
            job.Property(j => j.LockedUntil).HasColumnName("locked_until");
            job.Property(j => j.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(JobLimits.IdempotencyKeyMaxLength);
            job.Property(j => j.RequestHash).HasColumnName("request_hash").HasMaxLength(JobLimits.RequestHashLength);
            // Not null ('' = no owner) so that it can take part in the unique key below: NULLs never conflict.
            job.Property(j => j.Owner).HasColumnName("owner").HasMaxLength(JobLimits.OwnerMaxLength).IsRequired()
                .HasDefaultValue(string.Empty);
            job.Property(j => j.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("now()");
            job.Property(j => j.StartedAt).HasColumnName("started_at");
            job.Property(j => j.FinishedAt).HasColumnName("finished_at");
            job.Property(j => j.Error).HasColumnName("error").HasMaxLength(JobLimits.ErrorMaxLength);
            job.Property(j => j.ResultJson).HasColumnName("result").HasColumnType("jsonb");
            job.Property(j => j.TraceParent).HasColumnName("trace_parent").HasMaxLength(128);

            // Same key, same kind, same owner: one job (ON CONFLICT target). NULL keys never conflict. Per owner, so one
            // user's key can never return (or block) another user's job.
            job.HasIndex(j => new { j.Kind, j.Owner, j.IdempotencyKey })
                .IsUnique()
                .HasDatabaseName("ux_jobs_kind_owner_idempotency_key");

            // The claim query: due queued jobs in order. Partial, so finished jobs do not bloat it.
            job.HasIndex(j => j.NextAttemptAt)
                .HasFilter("status = 'Queued'")
                .HasDatabaseName("ix_jobs_due");

            // Lease recovery: running jobs whose lease ended.
            job.HasIndex(j => j.LockedUntil)
                .HasFilter("status = 'Running'")
                .HasDatabaseName("ix_jobs_leases");

            // Idempotency-key expiry: keyed jobs by age.
            job.HasIndex(j => j.CreatedAt)
                .HasFilter("idempotency_key IS NOT NULL")
                .HasDatabaseName("ix_jobs_idempotency_keys");

            // Retention purge of finished jobs.
            job.HasIndex(j => j.FinishedAt)
                .HasFilter("finished_at IS NOT NULL")
                .HasDatabaseName("ix_jobs_finished");
        });
    }
}

/// <summary>Size limits shared by the store and the API.</summary>
public static class JobLimits
{
    public const int IdempotencyKeyMaxLength = 200;

    /// <summary>SHA-256 in lowercase hex.</summary>
    public const int RequestHashLength = 64;
    public const int ErrorMaxLength = 2000;
    public const int OwnerMaxLength = 200;
}
