using KYC.Application.Abstractions.Idempotency;
using KYC.Write.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace KYC.Write.Infrastructure.EventSourcing;

/// <summary>
/// The <c>idempotency_keys</c> table as an index of the idempotency records (ADR 0006): the authoritative copy is in
/// the metadata of the events the request appended; the index finds it without reading streams, and expires it.
/// </summary>
public interface IIdempotencyIndex
{
    Task<IdempotencyRecord?> FindAsync(string key, CancellationToken cancellationToken);

    /// <summary>Stores the records; one already stored (another request, or a repair) is left as it is.</summary>
    Task AddAsync(IReadOnlyList<IdempotencyRecord> records, CancellationToken cancellationToken);
}

/// <summary><see cref="IIdempotencyIndex"/> on the write database (both providers).</summary>
public sealed class EfIdempotencyIndex(ApplicationDbContext dbContext) : IIdempotencyIndex
{
    public Task<IdempotencyRecord?> FindAsync(string key, CancellationToken cancellationToken) =>
        dbContext.IdempotencyKeys.AsNoTracking().SingleOrDefaultAsync(record => record.Key == key, cancellationToken);

    public async Task AddAsync(IReadOnlyList<IdempotencyRecord> records, CancellationToken cancellationToken)
    {
        foreach (var record in records)
        {
            if (await dbContext.IdempotencyKeys.AsNoTracking().AnyAsync(r => r.Key == record.Key, cancellationToken))
            {
                continue;
            }

            dbContext.IdempotencyKeys.Add(record);
            try
            {
                await dbContext.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                // Stored at the same moment by another request (or a repair)? Then it holds the same record.
                dbContext.Entry(record).State = EntityState.Detached;
                if (!await dbContext.IdempotencyKeys.AsNoTracking().AnyAsync(r => r.Key == record.Key, CancellationToken.None))
                {
                    throw;
                }
            }
            finally
            {
                dbContext.Entry(record).State = EntityState.Detached;
            }
        }
    }
}

/// <summary>An <see cref="IIdempotencyIndex"/> in memory, for tests.</summary>
public sealed class InMemoryIdempotencyIndex : IIdempotencyIndex
{
    public System.Collections.Concurrent.ConcurrentDictionary<string, IdempotencyRecord> Records { get; } = new();

    public Task<IdempotencyRecord?> FindAsync(string key, CancellationToken cancellationToken) =>
        Task.FromResult(Records.GetValueOrDefault(key));

    public Task AddAsync(IReadOnlyList<IdempotencyRecord> records, CancellationToken cancellationToken)
    {
        foreach (var record in records)
        {
            Records.TryAdd(record.Key, record);
        }

        return Task.CompletedTask;
    }
}
