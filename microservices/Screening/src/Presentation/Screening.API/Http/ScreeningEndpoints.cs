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

        screenings.MapGet("/{id:guid}", async (Guid id, ISender sender, CancellationToken cancellationToken) =>
                (await sender.Send(new GetScreeningCheckQuery(id), cancellationToken)).ToHttpResult())
            .WithName("GetScreening")
            .WithSummary("One screening check.")
            .Produces<ScreeningCheckDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        return endpoints;
    }

    /// <summary>Maps a <see cref="Result{T}"/> onto an HTTP result; failures become RFC 9457 problem details.</summary>
    private static Microsoft.AspNetCore.Http.IResult ToHttpResult<T>(this Result<T> result)
    {
        if (result.Status == ResultStatus.Ok)
        {
            return TypedResults.Ok(result.Value);
        }

        var (statusCode, title) = result.Status switch
        {
            ResultStatus.NotFound => (StatusCodes.Status404NotFound, "Resource not found."),
            ResultStatus.Invalid => (StatusCodes.Status400BadRequest, "The request is invalid."),
            ResultStatus.Conflict => (StatusCodes.Status409Conflict, "The request conflicts with the current state."),
            _ => (StatusCodes.Status500InternalServerError, "The request could not be completed."),
        };

        var detail = string.Join(" ", result.Errors);
        return TypedResults.Problem(detail: detail.Length == 0 ? null : detail, statusCode: statusCode, title: title);
    }
}
