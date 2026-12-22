using Microsoft.EntityFrameworkCore;
using Screening.Application.UseCases.Screenings.DTOs;
using Screening.Application.UseCases.Screenings.Repositories;
using Screening.Domain.ScreeningChecks;

namespace Screening.Infrastructure.Persistence;

/// <summary>
/// EF Core implementation of both ports: the domain's <see cref="IScreeningCheckRepository"/> (tracked aggregates for the
/// write side) and the application's <see cref="IScreeningCheckReader"/> (no-tracking DTOs for reads).
/// </summary>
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

    // The purge's candidates: the same filter as NameRetentionPolicy.IsDue (a test checks both on the same rows), served
    // by the partial index ix_screening_checks_name_retention however long the table grows. Tracked: the purge erases
    // each through ScreeningCheck.ForgetNameIfDue, and the concurrency token on screened_name keeps two replicas that
    // picked the same rows from both writing them.
    public async Task<IReadOnlyList<ScreeningCheck>> ListHoldingNameScreenedBeforeAsync(
        DateTime erasableBefore, int batchSize, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);
        return await Checks
            .Where(check => check.ScreenedName != null && check.ScreenedOnUtc < erasableBefore)
            .OrderBy(check => check.ScreenedOnUtc)
            .ThenBy(check => check.Id)
            .Take(batchSize)
            .ToListAsync(cancellationToken);
    }

    // Newest version of the details first (RequestedOnUtc, unique per customer); then the screening time and the id
    // (UUID v7, time-ordered) for rows from before that rule.
    private IQueryable<ScreeningCheck> CustomerChecks(Guid customerId) =>
        Checks.Where(check => check.Kind == ScreeningKind.Customer && check.CustomerId == customerId)
            .OrderByDescending(check => check.RequestedOnUtc)
            .ThenByDescending(check => check.ScreenedOnUtc)
            .ThenByDescending(check => check.Id);
}
