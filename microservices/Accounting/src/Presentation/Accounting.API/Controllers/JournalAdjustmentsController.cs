using Accounting.API.Http;
using Accounting.Application.UseCases.Journal;
using Accounting.Application.UseCases.Reports;
using Accounting.Infrastructure.Authentication;
using Mehedi.Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Accounting.API.Controllers;

/// <summary>
/// Corrections to the ledger: reversing an entry. Requires <c>accounting:adjust</c> only (not also <c>accounting:read</c>):
/// it is a controller of its own because ASP.NET Core combines a controller's <c>[Authorize]</c> policies with the
/// action's, so under <see cref="LedgerController"/> the read policy would apply as well.
/// </summary>
[ApiController]
[Route("api")]
[Authorize(Policy = AuthenticationExtensions.AdjustPermission)]
public sealed class JournalAdjustmentsController(IMediator mediator) : ControllerBase
{
    private const string LedgerControllerName = "Ledger";

    /// <summary>
    /// Reverses an entry (body <c>{"reason": "…"}</c>): <c>201</c> with the new reversal, or <c>200</c> with the existing
    /// one if the entry was reversed before (idempotent by state, so no <c>Idempotency-Key</c> is needed). A reversal
    /// cannot be reversed (<c>409</c>).
    /// </summary>
    [HttpPost("journal-entries/{entryId:guid}/reversal")]
    [ProducesResponseType<JournalEntryDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<JournalEntryDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Reverse(Guid entryId, [FromBody] ReverseEntryRequest body, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        var requestedBy = User.FindFirst("sub")?.Value ?? "anonymous";
        var result = await mediator.Send(new ReverseEntryCommand(entryId, body.Reason ?? string.Empty, requestedBy), cancellationToken)
            .ConfigureAwait(false);
        return result.ToActionResult(this, reversed => reversed.Created
            ? CreatedAtAction(nameof(LedgerController.Entry), LedgerControllerName, new { entryId = reversed.Reversal.Id }, reversed.Reversal)
            : Ok(reversed.Reversal));
    }
}
