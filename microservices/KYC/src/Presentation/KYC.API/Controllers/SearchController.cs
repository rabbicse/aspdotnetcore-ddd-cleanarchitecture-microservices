using KYC.API.Http;
using KYC.Application.UseCases.Customers.DTOs;
using KYC.Application.UseCases.Customers.Queries;
using Mehedi.Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace KYC.API.Controllers;

/// <summary>Full-text customer search, served by the Elasticsearch index (eventually consistent with writes).</summary>
[ApiController]
[Authorize(Policy = "kyc:read")]
[Route("api/customers/search")]
public class SearchController(IMediator mediator) : ControllerBase
{
    /// <summary>Searches customers by name: typo tolerant and prefix aware, best match first.</summary>
    /// <param name="q">The text to search for (1 to 100 characters).</param>
    /// <param name="status">Optional status filter: <c>Pending</c>, <c>Verified</c> or <c>Rejected</c> (any casing).</param>
    /// <param name="page">1-based page number (default 1).</param>
    /// <param name="pageSize">Hits per page, 1 to 100 (default 20).</param>
    /// <param name="cancellationToken">Aborted when the client disconnects.</param>
    /// <response code="200">One page of hits (possibly empty) with the total number of matches.</response>
    /// <response code="400">A parameter is missing or out of range. The body lists the failing fields.</response>
    /// <response code="503">The search engine is unavailable.</response>
    [HttpGet]
    [ProducesResponseType<CustomerSearchResults>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Search(
        [FromQuery] string? q,
        [FromQuery] string? status,
        [FromQuery] int page = SearchCustomersQuery.DefaultPage,
        [FromQuery] int pageSize = SearchCustomersQuery.DefaultPageSize,
        CancellationToken cancellationToken = default)
    {
        // A missing q reaches the validator as empty, so the client gets the usual field-level 400.
        var result = await mediator.Send(
            new SearchCustomersQuery(q ?? string.Empty, status, page, pageSize), cancellationToken);

        return result.ToActionResult(this);
    }
}
