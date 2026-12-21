using Microsoft.EntityFrameworkCore;
using Screening.Application.Idempotency;
using Screening.Application.UseCases.Sanctions.DTOs;
using Screening.Application.UseCases.Sanctions.Repositories;
using Screening.Domain.Sanctions;

namespace Screening.Infrastructure.Persistence;

/// <summary>
/// EF Core implementation of both ports of table <c>sanctions_entries</c>: the domain's
/// <see cref="ISanctionsEntryRepository"/> (tracked aggregates) and the application's <see cref="ISanctionsEntryReader"/>
/// (no-tracking DTOs and the fingerprint).
/// </summary>
public sealed class SanctionsEntryRepository(ScreeningDbContext dbContext) : ISanctionsEntryRepository, ISanctionsEntryReader
{
    private DbSet<SanctionsEntry> Entries => dbContext.Set<SanctionsEntry>();

    public void Add(SanctionsEntry entry) => Entries.Add(entry);

    public Task<SanctionsEntry?> FindAsync(Guid id, CancellationToken cancellationToken = default) =>
        Entries.FirstOrDefaultAsync(entry => entry.Id == id, cancellationToken);

    public async Task<SanctionsEntryDto?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var entry = await Entries.AsNoTracking().FirstOrDefaultAsync(entry => entry.Id == id, cancellationToken);
        return entry is null ? null : SanctionsEntryDto.From(entry);
    }

    public async Task<IReadOnlyList<SanctionsEntryDto>> ListAsync(bool includeRemoved, int limit, CancellationToken cancellationToken = default)
    {
        var entries = await Entries.AsNoTracking()
            .Where(entry => includeRemoved || entry.IsActive)
            .OrderBy(entry => entry.NormalisedName)
            .ThenBy(entry => entry.Id)
            .Take(limit)
            .ToListAsync(cancellationToken);
        return [.. entries.Select(SanctionsEntryDto.From)];
    }

    public async Task<SanctionsListChecksum> GetChecksumAsync(CancellationToken cancellationToken = default)
    {
        // One round trip: count and sum over every row (active or removed), as the index holds them all.
        var checksum = await Entries.AsNoTracking()
            .GroupBy(_ => 1)
            .Select(group => new { Count = group.LongCount(), VersionSum = group.Sum(entry => entry.Version) })
            .FirstOrDefaultAsync(cancellationToken);
        return checksum is null ? new SanctionsListChecksum(0, 0) : new SanctionsListChecksum(checksum.Count, checksum.VersionSum);
    }
}

/// <summary>The <c>idempotency_keys</c> table.</summary>
public sealed class EfIdempotencyStore(ScreeningDbContext dbContext) : IIdempotencyStore
{
    private DbSet<IdempotencyRecord> Records => dbContext.Set<IdempotencyRecord>();

    public Task<IdempotencyRecord?> FindAsync(string key, CancellationToken cancellationToken) =>
        Records.SingleOrDefaultAsync(record => record.Key == key, cancellationToken);

    public void Add(IdempotencyRecord record) => Records.Add(record);

    public Task<int> DeleteExpiredAsync(DateTime now, int batchSize, CancellationToken cancellationToken) =>
        Records
            .Where(record => Records
                .Where(expired => expired.ExpiresOnUtc <= now)
                .OrderBy(expired => expired.ExpiresOnUtc)
                .Take(batchSize)
                .Select(expired => expired.Key)
                .Contains(record.Key))
            .ExecuteDeleteAsync(cancellationToken);
}
