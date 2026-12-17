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
    public async Task<JobEnqueueResult> EnqueueAsync<TPayload>(
        TPayload payload,
        string? idempotencyKey = null,
        string? owner = null,
        CancellationToken cancellationToken = default)
        where TPayload : notnull
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (idempotencyKey is not null && (idempotencyKey.Length == 0 || idempotencyKey.Length > JobLimits.IdempotencyKeyMaxLength))
        {
            throw new ArgumentException(
                $"An idempotency key must be 1 to {JobLimits.IdempotencyKeyMaxLength} characters.", nameof(idempotencyKey));
        }

        if (owner is not null && (owner.Length == 0 || owner.Length > JobLimits.OwnerMaxLength))
        {
            throw new ArgumentException($"An owner must be 1 to {JobLimits.OwnerMaxLength} characters.", nameof(owner));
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
            CurrentTraceParent(),
            owner ?? string.Empty,
            RequestHash(descriptor.Kind, owner, idempotencyKey, payloadJson));

        var (id, outcome) = await store.EnqueueAsync(job, cancellationToken);
        return new JobEnqueueResult(new JobId(id), outcome switch
        {
            EnqueueOutcome.Created => JobEnqueueOutcome.Created,
            EnqueueOutcome.Existing => JobEnqueueOutcome.Existing,
            _ => JobEnqueueOutcome.KeyReused,
        });
    }

    public async Task<JobSnapshot?> GetAsync(JobId id, CancellationToken cancellationToken = default)
    {
        var job = await store.GetAsync(id.Value, cancellationToken);
        return job?.ToSnapshot();
    }

    /// <summary>
    /// SHA-256 (hex) of the payload, salted with the kind, owner and key (the payload may hold personal data), or null
    /// without a key. The payload is serialized from the declared type, so the same request gives the same hash.
    /// </summary>
    internal static string? RequestHash(string kind, string? owner, string? idempotencyKey, string payloadJson)
    {
        if (idempotencyKey is null)
        {
            return null;
        }

        var salted = System.Text.Encoding.UTF8.GetBytes($"{kind}:{owner}:{idempotencyKey}\n{payloadJson}");
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(salted));
    }

    private static string? CurrentTraceParent() =>
        Activity.Current is { IdFormat: ActivityIdFormat.W3C } activity ? activity.Id : null;
}
