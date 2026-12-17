using Screening.Application.UseCases.Screenings.DTOs;
using Screening.Domain.ScreeningChecks;

namespace Screening.Application.UseCases.Screenings.Repositories;

/// <summary>The write side's port for <see cref="ScreeningCheck"/>: the aggregate, tracked for the unit of work.</summary>
public interface IScreeningCheckRepository
{
    /// <summary>Adds a new check; the unit of work saves it and stages its events in the outbox.</summary>
    void Add(ScreeningCheck check);

    /// <summary>The check that the event <paramref name="eventId"/> asked for, if there is one (idempotency).</summary>
    Task<ScreeningCheck?> FindBySourceEventAsync(Guid eventId, CancellationToken cancellationToken = default);

    /// <summary>The check of a transfer, if it was screened already. A transfer is screened once.</summary>
    Task<ScreeningCheck?> FindByTransferAsync(Guid transferId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The customer's latest customer check (the screening of the newest version of their details, by
    /// <see cref="ScreeningCheck.RequestedOnUtc"/>), or <see langword="null"/> if Screening has never screened them.
    /// </summary>
    Task<ScreeningCheck?> FindLatestForCustomerAsync(Guid customerId, CancellationToken cancellationToken = default);
}

/// <summary>The read side's port: checks as <see cref="ScreeningCheckDto"/>s, never tracked, never with the name.</summary>
public interface IScreeningCheckReader
{
    Task<ScreeningCheckDto?> GetAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>The customer's checks (customer checks only), newest details version first, at most <paramref name="limit"/>.</summary>
    Task<IReadOnlyList<ScreeningCheckDto>> ListForCustomerAsync(Guid customerId, int limit, CancellationToken cancellationToken = default);

    /// <summary>The transfer's checks (one, normally), newest first, at most <paramref name="limit"/>.</summary>
    Task<IReadOnlyList<ScreeningCheckDto>> ListForTransferAsync(Guid transferId, int limit, CancellationToken cancellationToken = default);
}
