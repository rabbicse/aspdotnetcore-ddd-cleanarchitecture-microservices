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

    // Newest version of the details first (RequestedOnUtc, unique per customer); then the screening time and the id
    // (UUID v7, time-ordered) for rows from before that rule.
    private IQueryable<ScreeningCheck> CustomerChecks(Guid customerId) =>
        Checks.Where(check => check.Kind == ScreeningKind.Customer && check.CustomerId == customerId)
            .OrderByDescending(check => check.RequestedOnUtc)
            .ThenByDescending(check => check.ScreenedOnUtc)
            .ThenByDescending(check => check.Id);
}
