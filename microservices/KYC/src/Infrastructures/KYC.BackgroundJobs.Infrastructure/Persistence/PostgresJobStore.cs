using Microsoft.EntityFrameworkCore;

namespace KYC.BackgroundJobs.Infrastructure.Persistence;

/// <summary>
/// <see cref="IJobStore"/> on PostgreSQL. State changes are single SQL statements; every timestamp comes from the
/// database clock, so workers on different machines agree on "now" and on lease expiry.
/// </summary>
internal sealed class PostgresJobStore(IDbContextFactory<JobsDbContext> contextFactory) : IJobStore
{
    /// <summary>The <c>LISTEN/NOTIFY</c> channel that tells idle workers a job is due.</summary>
    public const string NotificationChannel = "kyc_jobs";

    private const string LeaseExpiredError =
        "The worker running the job stopped before finishing it (its lease expired).";

    public async Task<(Guid Id, EnqueueOutcome Outcome)> EnqueueAsync(NewJob job, CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);

        var inserted = await db.Database.SqlQuery<Guid>($$"""
            INSERT INTO jobs.jobs
                (id, kind, payload, status, attempts, max_attempts, next_attempt_at, idempotency_key, request_hash, owner, created_at, trace_parent)
            VALUES
                ({{job.Id}}, {{job.Kind}}, CAST({{job.PayloadJson}} AS jsonb), 'Queued', 0, {{job.MaxAttempts}}, now(),
                 {{job.IdempotencyKey}}, {{job.RequestHash}}, {{job.Owner}}, now(), {{job.TraceParent}})
            ON CONFLICT (kind, owner, idempotency_key) DO NOTHING
            RETURNING id AS "Value"
            """).ToListAsync(cancellationToken);

        if (inserted.Count == 0)
        {
            // The key is taken. ON CONFLICT waited for the other insert to commit, so a new statement sees its row.
            var existing = await db.Jobs.AsNoTracking()
                .Where(j => j.Kind == job.Kind && j.Owner == job.Owner && j.IdempotencyKey == job.IdempotencyKey)
                .Select(j => new { j.Id, j.RequestHash })
                .SingleAsync(cancellationToken);

            // An older job without a hash cannot be compared: it is returned, as before hashes were stored.
            var sameRequest = existing.RequestHash is null || existing.RequestHash == job.RequestHash;
            return (existing.Id, sameRequest ? EnqueueOutcome.Existing : EnqueueOutcome.KeyReused);
        }

        // Autocommit: the insert is already visible, so a woken worker will find it.
        await NotifyAsync(db, cancellationToken);
        return (inserted[0], EnqueueOutcome.Created);
    }

    public async Task<JobRecord?> GetAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await db.Jobs.AsNoTracking().SingleOrDefaultAsync(job => job.Id == id, cancellationToken);
    }

    public async Task<IReadOnlyList<JobRecord>> ClaimAsync(
        string workerId, int maxJobs, TimeSpan lease, CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);

        // One statement: lock due rows other workers have not locked (SKIP LOCKED, so competing workers never wait on
        // or double-claim a row), mark them Running under this worker's lease and return them. ARRAY(...) makes the
        // planner run the locking subquery exactly once, so LIMIT is honoured.
        return await db.Jobs.FromSql($$"""
            UPDATE jobs.jobs AS j
            SET status = 'Running',
                attempts = j.attempts + 1,
                locked_by = {{workerId}},
                locked_until = now() + {{lease}},
                started_at = COALESCE(j.started_at, now())
            WHERE j.id = ANY(ARRAY(
                SELECT id FROM jobs.jobs
                WHERE status = 'Queued' AND next_attempt_at <= now()
                ORDER BY next_attempt_at
                LIMIT {{maxJobs}}
                FOR UPDATE SKIP LOCKED))
            RETURNING j.*
            """).AsNoTracking().ToListAsync(cancellationToken);
    }

    public async Task<bool> RenewLeaseAsync(
        Guid id, string workerId, int attempt, TimeSpan lease, CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var updated = await db.Database.ExecuteSqlAsync($$"""
            UPDATE jobs.jobs SET locked_until = now() + {{lease}}
            WHERE id = {{id}} AND status = 'Running' AND locked_by = {{workerId}} AND attempts = {{attempt}}
            """, cancellationToken);
        return updated == 1;
    }

    public async Task<bool> CompleteAsync(
        Guid id, string workerId, int attempt, string? resultJson, CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);

        // The payload is cleared on success (data minimisation: the customer now lives in the write model).
        var updated = await db.Database.ExecuteSqlAsync($$"""
            UPDATE jobs.jobs
            SET status = 'Succeeded', finished_at = now(), result = CAST({{resultJson}} AS jsonb), payload = '{}'::jsonb,
                error = NULL, locked_by = NULL, locked_until = NULL
            WHERE id = {{id}} AND status = 'Running' AND locked_by = {{workerId}} AND attempts = {{attempt}}
            """, cancellationToken);
        return updated == 1;
    }

    public async Task<string?> FailAsync(
        Guid id, string workerId, int attempt, string error, TimeSpan? retryAfter, CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);

        var permanent = retryAfter is null;
        var delay = retryAfter ?? TimeSpan.Zero;
        var status = await db.Database.SqlQuery<string>($$"""
            UPDATE jobs.jobs
            SET status = CASE WHEN {{permanent}} OR attempts >= max_attempts THEN 'Failed' ELSE 'Queued' END,
                finished_at = CASE WHEN {{permanent}} OR attempts >= max_attempts THEN now() ELSE NULL END,
                next_attempt_at = CASE WHEN {{permanent}} OR attempts >= max_attempts
                                       THEN next_attempt_at ELSE now() + {{delay}} END,
                error = {{error}}, locked_by = NULL, locked_until = NULL
            WHERE id = {{id}} AND status = 'Running' AND locked_by = {{workerId}} AND attempts = {{attempt}}
            RETURNING status AS "Value"
            """).ToListAsync(cancellationToken);
        return status.Count == 0 ? null : status[0];
    }

    public async Task<bool> ReleaseAsync(Guid id, string workerId, int attempt, CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var updated = await db.Database.ExecuteSqlAsync($$"""
            UPDATE jobs.jobs
            SET status = 'Queued', attempts = attempts - 1, next_attempt_at = now(), locked_by = NULL, locked_until = NULL
            WHERE id = {{id}} AND status = 'Running' AND locked_by = {{workerId}} AND attempts = {{attempt}}
            """, cancellationToken);
        if (updated == 1)
        {
            await NotifyAsync(db, cancellationToken);
        }

        return updated == 1;
    }

    public async Task<int> RecoverExpiredLeasesAsync(CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);

        // The attempt was counted when the crashed worker claimed the job, so a job that keeps killing its worker
        // still runs out of attempts.
        var statuses = await db.Database.SqlQuery<string>($$"""
            UPDATE jobs.jobs
            SET status = CASE WHEN attempts >= max_attempts THEN 'Failed' ELSE 'Queued' END,
                finished_at = CASE WHEN attempts >= max_attempts THEN now() ELSE NULL END,
                next_attempt_at = now(),
                error = {{LeaseExpiredError}}, locked_by = NULL, locked_until = NULL
            WHERE status = 'Running' AND locked_until < now()
            RETURNING status AS "Value"
            """).ToListAsync(cancellationToken);

        var requeued = statuses.Count(status => status == "Queued");
        if (requeued > 0)
        {
            await NotifyAsync(db, cancellationToken);
        }

        return requeued;
    }

    public async Task<int> PurgeFinishedAsync(TimeSpan retention, CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);

        // Bounded batches keep the delete (and its locks) short; the next maintenance round continues.
        return await db.Database.ExecuteSqlAsync($$"""
            DELETE FROM jobs.jobs
            WHERE id = ANY(ARRAY(
                SELECT id FROM jobs.jobs
                WHERE finished_at IS NOT NULL AND finished_at < now() - {{retention}}
                LIMIT 1000))
            """, cancellationToken);
    }

    public async Task<int> ExpireIdempotencyKeysAsync(TimeSpan lifetime, CancellationToken cancellationToken)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);

        // The job stays (readable by id until its retention ends); only its key stops answering, so it may be reused.
        return await db.Database.ExecuteSqlAsync($$"""
            UPDATE jobs.jobs SET idempotency_key = NULL, request_hash = NULL
            WHERE id = ANY(ARRAY(
                SELECT id FROM jobs.jobs
                WHERE idempotency_key IS NOT NULL AND created_at < now() - {{lifetime}}
                LIMIT 1000))
            """, cancellationToken);
    }

    private static Task<int> NotifyAsync(JobsDbContext db, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlAsync($"SELECT pg_notify({NotificationChannel}, '')", cancellationToken);
}
