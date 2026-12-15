using System.Diagnostics;
using System.Text.Json;
using KYC.Application.Abstractions.Jobs;
using KYC.BackgroundJobs.Infrastructure.Persistence;
using Microsoft.Extensions.Options;

namespace KYC.BackgroundJobs.Infrastructure;

/// <summary>Queues jobs in, and reads them from, the PostgreSQL job table.</summary>
internal sealed class PostgresJobScheduler(
    IJobStore store,
    JobTypeRegistry registry,
    IOptions<BackgroundJobOptions> options) : IJobScheduler, IJobStatusReader
{
    public async Task<JobId> EnqueueAsync<TPayload>(
        TPayload payload,
        string? idempotencyKey = null,
        CancellationToken cancellationToken = default)
        where TPayload : notnull
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (idempotencyKey is not null && (idempotencyKey.Length == 0 || idempotencyKey.Length > JobLimits.IdempotencyKeyMaxLength))
        {
            throw new ArgumentException(
                $"An idempotency key must be 1 to {JobLimits.IdempotencyKeyMaxLength} characters.", nameof(idempotencyKey));
        }

        var descriptor = registry.GetByPayloadType(typeof(TPayload));

        // Serialized as the declared type: no $type metadata, nothing a stored row could use to pick a type.
        var payloadJson = JsonSerializer.Serialize(payload, JobTypeRegistry.SerializerOptions);

        var job = new NewJob(
            Guid.CreateVersion7(),
            descriptor.Kind,
            payloadJson,
            descriptor.MaxAttempts > 0 ? descriptor.MaxAttempts : options.Value.MaxAttempts,
            idempotencyKey,
            CurrentTraceParent());

        var (id, _) = await store.EnqueueAsync(job, cancellationToken);
        return new JobId(id);
    }

    public async Task<JobSnapshot?> GetAsync(JobId id, CancellationToken cancellationToken = default)
    {
        var job = await store.GetAsync(id.Value, cancellationToken);
        return job?.ToSnapshot();
    }

    private static string? CurrentTraceParent() =>
        Activity.Current is { IdFormat: ActivityIdFormat.W3C } activity ? activity.Id : null;
}
