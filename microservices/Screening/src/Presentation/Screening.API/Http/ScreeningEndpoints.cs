using Mehedi.Application.SharedKernel.Enums;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Mediator;
using Screening.Application.UseCases.Screenings.DTOs;
using Screening.Application.UseCases.Screenings.Queries;
using Screening.Infrastructure.Authentication;

namespace Screening.API.Http;

/// <summary>
/// The read API, for operators, demos and E2E assertions (no service calls it: Kafka is the only link). Policy
/// <c>screening:read</c>; allow-all when auth is off (Development, Testing, Docker).
/// </summary>
internal static class ScreeningEndpoints
{
    public static IEndpointRouteBuilder MapScreenings(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var screenings = endpoints.MapGroup("/api/screenings")
            .WithTags("Screenings")
            .RequireAuthorization(AuthenticationExtensions.ReadPermission);

        screenings.MapGet("/", async (Guid? customerId, Guid? transferId, ISender sender, CancellationToken cancellationToken) =>
                (await sender.Send(new ListScreeningChecksQuery(customerId, transferId), cancellationToken)).ToHttpResult())
            .WithName("ListScreenings")
            .WithSummary("The latest checks of one customer (?customerId=) or one transfer (?transferId=), newest first.")
            .Produces<IReadOnlyList<ScreeningCheckDto>>()
            .ProducesValidationProblem();

        screenings.MapGet("/search", async (
                    string? q, string? outcome, DateTime? from, DateTime? to, int? page, int? pageSize,
                    ISender sender, CancellationToken cancellationToken) =>
                (await sender.Send(
                    new SearchScreeningChecksQuery(q, outcome, from, to, page ?? 1, pageSize ?? SearchScreeningChecksQuery.DefaultPageSize),
                    cancellationToken)).ToHttpResult())
            .WithName("SearchScreenings")
            .WithSummary("Searches the checks (Elasticsearch, about a second behind): q = an id, a reason code or a name (fuzzy); " +
                         "outcome = Cleared or Flagged; from/to = screening time (UTC). Never returns a name.")
            .Produces<ScreeningCheckSearchResults>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        screenings.MapGet("/{id:guid}", async (Guid id, ISender sender, CancellationToken cancellationToken) =>
                (await sender.Send(new GetScreeningCheckQuery(id), cancellationToken)).ToHttpResult())
            .WithName("GetScreening")
            .WithSummary("One screening check.")
            .Produces<ScreeningCheckDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        return endpoints;
    }
}
