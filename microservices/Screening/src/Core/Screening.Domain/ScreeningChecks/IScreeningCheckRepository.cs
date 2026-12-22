namespace Screening.Domain.ScreeningChecks;

/// <summary>
/// The write side's port for <see cref="ScreeningCheck"/>: the aggregate, tracked for the unit of work. Aggregates
/// only; reads that return DTOs are Screening.Application's <c>IScreeningCheckReader</c>.
/// </summary>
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

    /// <summary>
    /// The customer's customer checks that still hold a screened name, tracked (so <see cref="ScreeningCheck.ForgetName"/>
    /// is saved by the unit of work). Empty once they were erased.
    /// </summary>
    Task<IReadOnlyList<ScreeningCheck>> ListCustomerChecksHoldingNameAsync(Guid customerId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Up to <paramref name="batchSize"/> checks that still hold a name and were screened before
    /// <paramref name="erasableBefore"/> (<see cref="NameRetentionPolicy.ErasableBefore"/>), oldest first, tracked: the
    /// candidates of the name purge. The purge still asks <see cref="ScreeningCheck.ForgetNameIfDue"/> for each, so the
    /// policy, not this filter, decides; the filter only has to match <see cref="NameRetentionPolicy.IsDue"/> (a test
    /// checks both on the same rows).
    /// </summary>
    Task<IReadOnlyList<ScreeningCheck>> ListHoldingNameScreenedBeforeAsync(
        DateTime erasableBefore, int batchSize, CancellationToken cancellationToken = default);
}
