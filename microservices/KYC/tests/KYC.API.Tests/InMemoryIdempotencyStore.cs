using System.Collections.Concurrent;
using KYC.Application.Abstractions.Idempotency;

namespace KYC.API.Tests;

/// <summary>
/// Stands in for the <c>idempotency_keys</c> table. Staged records become visible when the fake unit of work saves
/// (<see cref="Commit"/>); a key that is already stored makes that save throw
/// <see cref="IdempotencyKeyInUseException"/>, like the real unit of work.
/// </summary>
public sealed class InMemoryIdempotencyStore : IIdempotencyStore
{
    private readonly ConcurrentQueue<IdempotencyRecord> _staged = new();
    private int _concurrentRequests;

    public ConcurrentDictionary<string, IdempotencyRecord> Records { get; } = new();

    /// <summary>
    /// Makes the next lookup see nothing while another request (with the same key) commits right after it: the
    /// request in hand then loses the race at its save, as when two requests with one key arrive together.
    /// </summary>
    public void SimulateConcurrentRequestOnNextLookup() => Interlocked.Exchange(ref _concurrentRequests, 1);

    public Task<IdempotencyRecord?> FindAsync(string key, CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _concurrentRequests, 0) == 1)
        {
            Records[key] = new IdempotencyRecord(key, "concurrent", "another-request", 201, "{}", DateTime.UtcNow);
            return Task.FromResult<IdempotencyRecord?>(null);
        }

        return Task.FromResult(Records.GetValueOrDefault(key));
    }

    public void Add(IdempotencyRecord record) => _staged.Enqueue(record);

    /// <summary>Drops what was staged (the save was refused for another reason).</summary>
    public void Discard()
    {
        while (_staged.TryDequeue(out _))
        {
        }
    }

    /// <summary>Saves what was staged; throws, saving none of it, when a key is already stored.</summary>
    public void Commit()
    {
        var staged = new List<IdempotencyRecord>();
        while (_staged.TryDequeue(out var record))
        {
            staged.Add(record);
        }

        if (staged.Any(record => Records.ContainsKey(record.Key)))
        {
            throw new IdempotencyKeyInUseException();
        }

        foreach (var record in staged)
        {
            Records[record.Key] = record;
        }
    }
}
