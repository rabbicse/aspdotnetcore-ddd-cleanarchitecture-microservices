using FluentValidation;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Mediator;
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
