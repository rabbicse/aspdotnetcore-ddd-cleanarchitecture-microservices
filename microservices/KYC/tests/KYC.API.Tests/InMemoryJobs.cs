using System.Collections.Concurrent;
using System.Text.Json;
using KYC.Application.Abstractions.Jobs;
using KYC.BackgroundJobs.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace KYC.API.Tests;

/// <summary>
/// Stands in for the PostgreSQL job store. Jobs go through the real registry (kind lookup, JSON payload round trip) and
/// the real handler, but run inline at enqueue time instead of on a worker.
/// </summary>
public sealed class InMemoryJobs(IServiceScopeFactory scopeFactory, JobTypeRegistry registry) : IJobScheduler, IJobStatusReader
{
    private readonly ConcurrentDictionary<Guid, JobSnapshot> _jobs = new();
    private readonly ConcurrentDictionary<(string Kind, string Owner, string Key), (Guid Id, string Payload)> _keys = new();

    public int Count => _jobs.Count;

    public async Task<JobEnqueueResult> EnqueueAsync<TPayload>(
        TPayload payload, string? idempotencyKey = null, string? owner = null, CancellationToken cancellationToken = default)
        where TPayload : notnull
    {
        var descriptor = registry.GetByPayloadType(typeof(TPayload));
        var id = Guid.CreateVersion7();
        var json = JsonSerializer.Serialize(payload, JobTypeRegistry.SerializerOptions);

        // Like the store: a key is unique per kind and owner, and returns its job only for the same payload.
        if (idempotencyKey is not null && !_keys.TryAdd((descriptor.Kind, owner ?? string.Empty, idempotencyKey), (id, json)))
        {
            var existing = _keys[(descriptor.Kind, owner ?? string.Empty, idempotencyKey)];
            return new JobEnqueueResult(
                new JobId(existing.Id), existing.Payload == json ? JobEnqueueOutcome.Existing : JobEnqueueOutcome.KeyReused);
        }

        var now = DateTimeOffset.UtcNow;

        await using var scope = scopeFactory.CreateAsyncScope();
        var result = await descriptor.InvokeAsync(
            scope.ServiceProvider, json, JobTypeRegistry.SerializerOptions, new JobContext(new JobId(id), 1, 5), cancellationToken);

        var succeeded = result.Outcome == JobOutcome.Succeeded;
        _jobs[id] = new JobSnapshot(
            new JobId(id),
            descriptor.Kind,
            succeeded ? JobStatus.Succeeded : result.Outcome == JobOutcome.PermanentFailure ? JobStatus.Failed : JobStatus.Queued,
            Attempts: 1,
            MaxAttempts: 5,
            CreatedAt: now,
            StartedAt: now,
            FinishedAt: succeeded || result.Outcome == JobOutcome.PermanentFailure ? now : null,
            NextAttemptAt: now,
            Error: result.Error,
            Result: result.Value is null
                ? null
                : JsonSerializer.SerializeToElement(result.Value, result.Value.GetType(), JobTypeRegistry.SerializerOptions),
            Owner: owner);

        return new JobEnqueueResult(new JobId(id), JobEnqueueOutcome.Created);
    }

    public Task<JobSnapshot?> GetAsync(JobId id, CancellationToken cancellationToken = default) =>
        Task.FromResult(_jobs.GetValueOrDefault(id.Value));
}
