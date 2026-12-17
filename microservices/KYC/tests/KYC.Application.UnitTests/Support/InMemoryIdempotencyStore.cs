using System.Collections.Concurrent;
using KYC.Application.Abstractions.Idempotency;

namespace KYC.Application.UnitTests.Support;

/// <summary>
/// Stands in for the <c>idempotency_keys</c> table. A record is visible once <see cref="Commit"/> runs (the tests call it
/// from the unit of work's <c>SaveChangesAsync</c>); a key another request committed first makes that commit throw
/// <see cref="IdempotencyKeyInUseException"/>, like the real unit of work.
/// </summary>
public sealed class InMemoryIdempotencyStore : IIdempotencyStore
{
    private readonly List<IdempotencyRecord> _staged = [];

    public ConcurrentDictionary<string, IdempotencyRecord> Records { get; } = new();

    public Task<IdempotencyRecord?> FindAsync(string key, CancellationToken cancellationToken) =>
        Task.FromResult(Records.GetValueOrDefault(key));

    public void Add(IdempotencyRecord record) => _staged.Add(record);

    /// <summary>Saves what was staged; throws when a key is already stored.</summary>
    public void Commit()
    {
        try
        {
            foreach (var record in _staged)
            {
                if (!Records.TryAdd(record.Key, record))
                {
                    throw new IdempotencyKeyInUseException();
                }
            }
        }
        finally
        {
            _staged.Clear();
        }
    }
}
