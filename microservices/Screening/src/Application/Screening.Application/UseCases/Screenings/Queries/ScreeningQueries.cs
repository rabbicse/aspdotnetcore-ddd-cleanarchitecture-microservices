using FluentValidation;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Mediator;
using Screening.Application.UseCases.Sanctions.Repositories;
using Screening.Application.UseCases.Screenings.DTOs;
using Screening.Application.UseCases.Screenings.Repositories;

namespace Screening.Application.UseCases.Screenings.Queries;

/// <summary>One check by id (<c>GET /api/screenings/{id}</c>).</summary>
public sealed record GetScreeningCheckQuery(Guid Id) : IRequest<Result<ScreeningCheckDto>>;

/// <summary>
/// The latest checks of one customer or one transfer (<c>GET /api/screenings?customerId=</c> or <c>?transferId=</c>),
/// newest first. Exactly one of the two must be given.
/// </summary>
public sealed record ListScreeningChecksQuery(Guid? CustomerId, Guid? TransferId) : IRequest<Result<IReadOnlyList<ScreeningCheckDto>>>
{
    /// <summary>How many checks a list returns at most.</summary>
    public const int Limit = 50;
}

public sealed class ListScreeningChecksQueryValidator : AbstractValidator<ListScreeningChecksQuery>
{
    public ListScreeningChecksQueryValidator()
    {
        RuleFor(query => query)
            .Must(query => query.CustomerId.HasValue ^ query.TransferId.HasValue)
            .WithName("query")
            .WithMessage("Give exactly one of customerId and transferId.");
        RuleFor(query => query.CustomerId).NotEqual(Guid.Empty).When(query => query.CustomerId.HasValue);
        RuleFor(query => query.TransferId).NotEqual(Guid.Empty).When(query => query.TransferId.HasValue);
    }
}

public sealed class GetScreeningCheckQueryHandler(IScreeningCheckReader reader)
    : IRequestHandler<GetScreeningCheckQuery, Result<ScreeningCheckDto>>
{
    public async Task<Result<ScreeningCheckDto>> Handle(GetScreeningCheckQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var check = await reader.GetAsync(request.Id, cancellationToken);
        return check is null ? Result<ScreeningCheckDto>.NotFound() : Result<ScreeningCheckDto>.Success(check);
    }
}

public sealed class ListScreeningChecksQueryHandler(IScreeningCheckReader reader)
    : IRequestHandler<ListScreeningChecksQuery, Result<IReadOnlyList<ScreeningCheckDto>>>
{
    public async Task<Result<IReadOnlyList<ScreeningCheckDto>>> Handle(ListScreeningChecksQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var checks = request.CustomerId is { } customerId
            ? await reader.ListForCustomerAsync(customerId, ListScreeningChecksQuery.Limit, cancellationToken)
            : await reader.ListForTransferAsync(request.TransferId!.Value, ListScreeningChecksQuery.Limit, cancellationToken);

        return Result<IReadOnlyList<ScreeningCheckDto>>.Success(checks);
    }
}

/// <summary>
/// Searches the checks index (<c>GET /api/screenings/search?q=&amp;outcome=&amp;from=&amp;to=</c>): fuzzy on the screened
/// name, exact on ids and reason codes, filtered by outcome and screening time.
/// </summary>
public sealed record SearchScreeningChecksQuery(string? Query, string? Outcome, DateTime? From, DateTime? To, int Page, int PageSize)
    : IRequest<Result<ScreeningCheckSearchResults>>
{
    public const int DefaultPageSize = 20;
    public const int MaxPageSize = 100;

    /// <summary>The outcomes a search can filter by (<c>outcome=</c>, any case).</summary>
    public static IReadOnlyList<string> Outcomes { get; } = ["Cleared", "Flagged"];
}

public sealed class SearchScreeningChecksQueryValidator : AbstractValidator<SearchScreeningChecksQuery>
{
    public SearchScreeningChecksQueryValidator()
    {
        RuleFor(query => query.Query).MaximumLength(200);
        RuleFor(query => query.Outcome)
            .Must(outcome => outcome is null || SearchScreeningChecksQuery.Outcomes.Contains(outcome, StringComparer.OrdinalIgnoreCase))
            .WithMessage("'outcome' must be Cleared or Flagged.");
        RuleFor(query => query.Page).GreaterThanOrEqualTo(1);
        RuleFor(query => query.PageSize).InclusiveBetween(1, SearchScreeningChecksQuery.MaxPageSize);
        RuleFor(query => query.To)
            .GreaterThanOrEqualTo(query => query.From)
            .When(query => query.From.HasValue && query.To.HasValue)
            .WithMessage("'to' must not be before 'from'.");
    }
}

public sealed class SearchScreeningChecksQueryHandler(IScreeningCheckSearch search)
    : IRequestHandler<SearchScreeningChecksQuery, Result<ScreeningCheckSearchResults>>
{
    public async Task<Result<ScreeningCheckSearchResults>> Handle(SearchScreeningChecksQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var outcome = request.Outcome is null
            ? null
            : SearchScreeningChecksQuery.Outcomes.First(known => string.Equals(known, request.Outcome, StringComparison.OrdinalIgnoreCase));
        try
        {
            return Result<ScreeningCheckSearchResults>.Success(await search.SearchAsync(
                string.IsNullOrWhiteSpace(request.Query) ? null : request.Query.Trim(),
                outcome, request.From, request.To, request.Page, request.PageSize, cancellationToken).ConfigureAwait(false));
        }
        catch (SearchUnavailableException)
        {
            return Result<ScreeningCheckSearchResults>.Unavailable("The search index cannot be reached right now. Retry later.");
        }
    }
}
