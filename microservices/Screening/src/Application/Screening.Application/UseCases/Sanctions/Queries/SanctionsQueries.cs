using FluentValidation;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Mediator;
using Screening.Application.UseCases.Sanctions.DTOs;
using Screening.Application.UseCases.Sanctions.Repositories;

namespace Screening.Application.UseCases.Sanctions.Queries;

/// <summary>The list as stored (<c>GET /api/sanctions</c>), from PostgreSQL: always current, no index involved.</summary>
public sealed record ListSanctionsEntriesQuery(bool IncludeRemoved) : IRequest<Result<IReadOnlyList<SanctionsEntryDto>>>
{
    /// <summary>The most entries one call returns.</summary>
    public const int Limit = 500;
}

/// <summary>One entry by id (<c>GET /api/sanctions/{id}</c>).</summary>
public sealed record GetSanctionsEntryQuery(Guid Id) : IRequest<Result<SanctionsEntryDto>>;

/// <summary>Fuzzy lookup in the sanctions index (<c>GET /api/sanctions/search?q=</c>), for operators.</summary>
public sealed record SearchSanctionsQuery(string Query, bool IncludeRemoved, int Limit) : IRequest<Result<SanctionsSearchResults>>
{
    public const int DefaultLimit = 20;
    public const int MaxLimit = 100;
}

public sealed class SearchSanctionsQueryValidator : AbstractValidator<SearchSanctionsQuery>
{
    public SearchSanctionsQueryValidator()
    {
        RuleFor(query => query.Query).NotEmpty().MaximumLength(200);
        RuleFor(query => query.Limit).InclusiveBetween(1, SearchSanctionsQuery.MaxLimit);
    }
}

public sealed class ListSanctionsEntriesQueryHandler(ISanctionsEntryRepository entries)
    : IRequestHandler<ListSanctionsEntriesQuery, Result<IReadOnlyList<SanctionsEntryDto>>>
{
    public async Task<Result<IReadOnlyList<SanctionsEntryDto>>> Handle(ListSanctionsEntriesQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Result<IReadOnlyList<SanctionsEntryDto>>.Success(
            await entries.ListAsync(request.IncludeRemoved, ListSanctionsEntriesQuery.Limit, cancellationToken).ConfigureAwait(false));
    }
}

public sealed class GetSanctionsEntryQueryHandler(ISanctionsEntryRepository entries)
    : IRequestHandler<GetSanctionsEntryQuery, Result<SanctionsEntryDto>>
{
    public async Task<Result<SanctionsEntryDto>> Handle(GetSanctionsEntryQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var entry = await entries.FindAsync(request.Id, cancellationToken).ConfigureAwait(false);
        return entry is null ? Result<SanctionsEntryDto>.NotFound() : Result<SanctionsEntryDto>.Success(SanctionsEntryDto.From(entry));
    }
}

public sealed class SearchSanctionsQueryHandler(ISanctionsMatcher index)
    : IRequestHandler<SearchSanctionsQuery, Result<SanctionsSearchResults>>
{
    public async Task<Result<SanctionsSearchResults>> Handle(SearchSanctionsQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            return Result<SanctionsSearchResults>.Success(
                await index.SearchAsync(request.Query, request.IncludeRemoved, request.Limit, cancellationToken).ConfigureAwait(false));
        }
        catch (SearchUnavailableException)
        {
            return Result<SanctionsSearchResults>.Unavailable("The sanctions index cannot be searched right now. Retry later.");
        }
    }
}

/// <summary>
/// Whether the sanctions index holds the same list as the table: compares their fingerprints (count, sum of versions).
/// Customer screening waits for it (an entry not indexed yet would be missed); the worker's readiness reports it.
/// </summary>
public sealed class SanctionsIndexReadiness(ISanctionsEntryRepository entries, ISanctionsMatcher index)
{
    /// <exception cref="SearchUnavailableException">The index cannot be reached.</exception>
    public async Task<SanctionsIndexSync> CheckAsync(CancellationToken cancellationToken = default)
    {
        // The index first: a change committed between the two reads then shows as "behind", never as "in sync".
        var indexed = await index.GetChecksumAsync(cancellationToken).ConfigureAwait(false);
        var table = await entries.GetChecksumAsync(cancellationToken).ConfigureAwait(false);
        return new SanctionsIndexSync(table, indexed);
    }
}
