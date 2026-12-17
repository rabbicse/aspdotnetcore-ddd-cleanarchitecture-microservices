using System.Security.Claims;
using Mehedi.Mediator;
using Screening.Application.Idempotency;
using Screening.Application.UseCases.Sanctions.Commands;
using Screening.Application.UseCases.Sanctions.DTOs;
using Screening.Application.UseCases.Sanctions.Queries;
using Screening.Infrastructure.Authentication;

namespace Screening.API.Http;

/// <summary>
/// The sanctions list's admin API (policy <c>screening:admin</c>; allow-all when auth is off). PostgreSQL is the source
/// of truth: a change is committed there and reaches the search index through Debezium within about a second.
/// </summary>
internal static class SanctionsEndpoints
{
    public const string IdempotencyKeyHeader = "Idempotency-Key";
    public const string ReplayedHeader = "Idempotency-Replayed";

    public static IEndpointRouteBuilder MapSanctions(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var sanctions = endpoints.MapGroup("/api/sanctions")
            .WithTags("Sanctions")
            .RequireAuthorization(AuthenticationExtensions.AdminPermission);

        sanctions.MapGet("/", async (bool? includeRemoved, ISender sender, CancellationToken cancellationToken) =>
                (await sender.Send(new ListSanctionsEntriesQuery(includeRemoved ?? false), cancellationToken)).ToHttpResult())
            .WithName("ListSanctionsEntries")
            .WithSummary("The sanctions list, from the database (at most 500 entries, by name); ?includeRemoved=true adds removed ones.")
            .Produces<IReadOnlyList<SanctionsEntryDto>>();

        sanctions.MapGet("/search", async (string? q, bool? includeRemoved, int? limit, ISender sender, CancellationToken cancellationToken) =>
                (await sender.Send(
                    new SearchSanctionsQuery(q ?? string.Empty, includeRemoved ?? false, limit ?? SearchSanctionsQuery.DefaultLimit),
                    cancellationToken)).ToHttpResult())
            .WithName("SearchSanctions")
            .WithSummary("Fuzzy lookup in the sanctions index (typos, accents, prefixes), best first.")
            .Produces<SanctionsSearchResults>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        sanctions.MapGet("/{id:guid}", async (Guid id, ISender sender, CancellationToken cancellationToken) =>
                (await sender.Send(new GetSanctionsEntryQuery(id), cancellationToken)).ToHttpResult())
            .WithName("GetSanctionsEntry")
            .WithSummary("One sanctions entry.")
            .Produces<SanctionsEntryDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        sanctions.MapPost("/", CreateAsync)
            .WithName("CreateSanctionsEntry")
            .WithSummary("Adds an entry. Requires an Idempotency-Key: the same key and body again returns the first answer " +
                         "(Idempotency-Replayed: true); another body is 422; a request with the key still running is 409.")
            .Produces<SanctionsEntryDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        sanctions.MapPut("/{id:guid}", async (Guid id, SanctionsEntryRequest body, ISender sender, CancellationToken cancellationToken) =>
                (await sender.Send(new UpdateSanctionsEntryCommand(id, body.FullName, body.Aliases, body.ListSource, body.Program), cancellationToken))
                .ToHttpResult())
            .WithName("UpdateSanctionsEntry")
            .WithSummary("Replaces an entry's names and codes. Safe to repeat: the same values change nothing.")
            .Produces<SanctionsEntryDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        sanctions.MapDelete("/{id:guid}", async (Guid id, ISender sender, CancellationToken cancellationToken) =>
                (await sender.Send(new RemoveSanctionsEntryCommand(id), cancellationToken)).ToHttpResult(_ => TypedResults.NoContent()))
            .WithName("RemoveSanctionsEntry")
            .WithSummary("Removes an entry (soft delete: kept as inactive, never matches again). Safe to repeat.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return endpoints;
    }

    private static async Task<IResult> CreateAsync(
        SanctionsEntryRequest body, HttpContext http, ClaimsPrincipal user, ISender sender, CancellationToken cancellationToken)
    {
        var key = http.Request.Headers[IdempotencyKeyHeader].ToString();
        if (string.IsNullOrWhiteSpace(key) || key.Length > IdempotencyKeys.MaxLength)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                [IdempotencyKeyHeader] = [$"The {IdempotencyKeyHeader} header is required: 1 to {IdempotencyKeys.MaxLength} characters, a new one per request."],
            });
        }

        // The key is scoped by the caller, so two operators who pick the same key never meet.
        var caller = user.FindFirst("sub")?.Value ?? "anonymous";
        var result = await sender.Send(
            new CreateSanctionsEntryCommand(body.FullName, body.Aliases, body.ListSource, body.Program, key, caller), cancellationToken);

        return result.ToHttpResult(response =>
        {
            switch (response.Outcome)
            {
                case IdempotentOutcome.KeyReused:
                    return TypedResults.Problem(
                        detail: "This Idempotency-Key was already used for a different request. Use a new key.",
                        statusCode: StatusCodes.Status422UnprocessableEntity,
                        title: "The idempotency key does not match the request.");
                case IdempotentOutcome.InProgress:
                    http.Response.Headers.RetryAfter = "1";
                    return TypedResults.Problem(
                        detail: "A request with this Idempotency-Key is still in progress. Retry it shortly with the same key.",
                        statusCode: StatusCodes.Status409Conflict,
                        title: "The request is still in progress.");
                case IdempotentOutcome.Replayed:
                    http.Response.Headers[ReplayedHeader] = "true";
                    break;
            }

            var entry = response.Body!;
            http.Response.Headers.Location = $"/api/sanctions/{entry.Id}";
            return TypedResults.Json(entry, statusCode: response.StatusCode);
        });
    }
}

/// <summary>The body of <c>POST /api/sanctions</c> and <c>PUT /api/sanctions/{id}</c>.</summary>
/// <param name="FullName">The listed name, at least two words.</param>
/// <param name="Aliases">Other names, each at least two words (at most 20).</param>
/// <param name="ListSource">Where the listing comes from, e.g. "DEMO".</param>
/// <param name="Program">The sanctions programme (optional).</param>
public sealed record SanctionsEntryRequest(string FullName, IReadOnlyList<string>? Aliases, string ListSource, string? Program);
