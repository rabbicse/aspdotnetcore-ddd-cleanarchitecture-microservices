using Mehedi.Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Payout.API.Http;
using Payout.Application.UseCases.Payouts.DTOs;
using Payout.Application.UseCases.Payouts.Queries;
using Payout.Infrastructure.Authentication;

namespace Payout.API.Controllers;

/// <summary>
/// Read-only view of the payouts, for operators, demos and end-to-end checks (no service calls it: Wallet learns the
/// outcome from <c>payout.results</c>). Requires the operator permission <c>payout:read</c> when auth is on.
/// </summary>
[ApiController]
[Route("api/payouts")]
[Authorize(Policy = AuthenticationExtensions.ReadPermission)]
[Produces("application/json")]
public sealed class PayoutsController(IMediator mediator) : ControllerBase
{
    /// <summary>One payout by its id.</summary>
    [HttpGet("{payoutId:guid}")]
    [ProducesResponseType<PayoutDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid payoutId, CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new GetPayoutQuery(payoutId), cancellationToken).ConfigureAwait(false);
        return result.ToActionResult(this);
    }

    /// <summary>The payout of a withdrawal: <c>GET /api/payouts?withdrawalId=…</c>.</summary>
    [HttpGet]
    [ProducesResponseType<PayoutDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetByWithdrawal([FromQuery] Guid? withdrawalId, CancellationToken cancellationToken)
    {
        if (withdrawalId is not { } id || id == Guid.Empty)
        {
            return Problem(
                title: "The request is invalid.",
                detail: "Query parameter 'withdrawalId' (a UUID) is required.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        var result = await mediator.Send(new GetPayoutByWithdrawalQuery(id), cancellationToken).ConfigureAwait(false);
        return result.ToActionResult(this);
    }
}
