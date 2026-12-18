using Microsoft.EntityFrameworkCore;
using Screening.Application.UseCases.Screenings.DTOs;
using Screening.Application.UseCases.Screenings.Repositories;
using Screening.Domain.ScreeningChecks;

namespace Screening.Infrastructure.Persistence;

/// <summary>EF Core implementation of both ports: tracked aggregates for the write side, no-tracking DTOs for reads.</summary>
public sealed class ScreeningCheckRepository(ScreeningDbContext dbContext) : IScreeningCheckRepository, IScreeningCheckReader
{
    private DbSet<ScreeningCheck> Checks => dbContext.Set<ScreeningCheck>();

    public void Add(ScreeningCheck check) => Checks.Add(check);

    public Task<ScreeningCheck?> FindBySourceEventAsync(Guid eventId, CancellationToken cancellationToken = default) =>
        Checks.FirstOrDefaultAsync(check => check.SourceEventId == eventId, cancellationToken);

    public Task<ScreeningCheck?> FindByTransferAsync(Guid transferId, CancellationToken cancellationToken = default) =>
        Checks.FirstOrDefaultAsync(check => check.TransferId == transferId, cancellationToken);

    public Task<ScreeningCheck?> FindLatestForCustomerAsync(Guid customerId, CancellationToken cancellationToken = default) =>
        CustomerChecks(customerId).FirstOrDefaultAsync(cancellationToken);

    public async Task<ScreeningCheckDto?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var check = await Checks.AsNoTracking().FirstOrDefaultAsync(check => check.Id == id, cancellationToken);
        return check is null ? null : ScreeningCheckDto.From(check);
    }

    public async Task<IReadOnlyList<ScreeningCheckDto>> ListForCustomerAsync(Guid customerId, int limit, CancellationToken cancellationToken = default)
    {
        var checks = await CustomerChecks(customerId).AsNoTracking().Take(limit).ToListAsync(cancellationToken);
        return [.. checks.Select(ScreeningCheckDto.From)];
    }

    public async Task<IReadOnlyList<ScreeningCheckDto>> ListForTransferAsync(Guid transferId, int limit, CancellationToken cancellationToken = default)
    {
        var checks = await Checks.AsNoTracking()
            .Where(check => check.TransferId == transferId)
            .OrderByDescending(check => check.ScreenedOnUtc)
            .ThenByDescending(check => check.Id)
            .Take(limit)
            .ToListAsync(cancellationToken);
        return [.. checks.Select(ScreeningCheckDto.From)];
    }

    public async Task<IReadOnlyList<ScreeningCheck>> ListCustomerChecksHoldingNameAsync(Guid customerId, CancellationToken cancellationToken = default) =>
        await Checks
            .Where(check => check.Kind == ScreeningKind.Customer && check.CustomerId == customerId && check.ScreenedName != null)
            .ToListAsync(cancellationToken);

    // One UPDATE ... WHERE id IN (SELECT id ... ORDER BY screened_on_utc LIMIT n). The outer WHERE repeats
    // "screened_name IS NOT NULL": when two replicas pick the same rows, the second waits for the first's row locks,
    // PostgreSQL re-checks that condition on the committed row, and the row is skipped instead of written twice (no
    // second CDC change, NameErasedOnUtc stays the first erasure's). The partial index
    // ix_screening_checks_name_retention keeps the inner query cheap as the table grows.
    public Task<int> ForgetNamesScreenedBeforeAsync(DateTime erasableBefore, DateTime now, int batchSize, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        var due = Checks
            .Where(check => check.ScreenedName != null && check.ScreenedOnUtc < erasableBefore)
            .OrderBy(check => check.ScreenedOnUtc)
            .ThenBy(check => check.Id)
            .Take(batchSize)
            .Select(check => check.Id);

        return Checks
            .Where(check => check.ScreenedName != null && check.ScreenedOnUtc < erasableBefore && due.Contains(check.Id))
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(check => check.ScreenedName, (string?)null)
                    .SetProperty(check => check.NameErasedOnUtc, now),
                cancellationToken);
    }

    // Newest version of the details first (RequestedOnUtc, unique per customer); then the screening time and the id
    // (UUID v7, time-ordered) for rows from before that rule.
    private IQueryable<ScreeningCheck> CustomerChecks(Guid customerId) =>
        Checks.Where(check => check.Kind == ScreeningKind.Customer && check.CustomerId == customerId)
            .OrderByDescending(check => check.RequestedOnUtc)
            .ThenByDescending(check => check.ScreenedOnUtc)
            .ThenByDescending(check => check.Id);
}
