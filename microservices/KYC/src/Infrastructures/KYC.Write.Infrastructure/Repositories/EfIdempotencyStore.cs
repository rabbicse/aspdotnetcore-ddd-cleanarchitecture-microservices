using KYC.Application.Abstractions.Idempotency;
using KYC.Write.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace KYC.Write.Infrastructure.Repositories;

/// <summary>The <c>idempotency_keys</c> table. Records are staged in the context and saved with the unit of work.</summary>
public sealed class EfIdempotencyStore(ApplicationDbContext dbContext) : IIdempotencyStore
{
    /// <inheritdoc />
    public Task<IdempotencyRecord?> FindAsync(string key, CancellationToken cancellationToken) =>
        dbContext.IdempotencyKeys.AsNoTracking().SingleOrDefaultAsync(record => record.Key == key, cancellationToken);

    /// <inheritdoc />
    public void Add(IdempotencyRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        dbContext.IdempotencyKeys.Add(record);
    }
}
