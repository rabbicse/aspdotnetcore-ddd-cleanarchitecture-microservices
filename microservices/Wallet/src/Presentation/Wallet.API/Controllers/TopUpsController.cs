using Mehedi.Mediator;
using Microsoft.AspNetCore.Mvc;
using Wallet.API.Http;
using Wallet.Application.UseCases.TopUps.DTOs;
using Wallet.Application.UseCases.TopUps.Queries;

namespace Wallet.API.Controllers;

/// <summary>
/// Where a top-up stands (case 3). Top-ups start with <c>POST /api/wallets/{walletId}/top-ups</c> (202) and finish when
/// the card gateway answers through Kafka: <c>Completed</c> (credited) or <c>Declined</c>.
/// </summary>
/// <remarks>The wallet's owner and operators (<c>wallet:read</c>) only; anyone else gets 403.</remarks>
[ApiController]
[Route("api/top-ups")]
public sealed class TopUpsController(IMediator mediator) : ControllerBase
{
    /// <summary>A top-up: <c>Pending</c> until the card gateway answers, then <c>Completed</c> or <c>Declined</c>.</summary>
    /// <response code="200">The top-up.</response>
    /// <response code="403">The top-up's wallet is not the caller's, and the caller is not an operator.</response>
    /// <response code="404">No top-up has this id.</response>
    [HttpGet("{topUpId:guid}")]
    [ProducesResponseType<TopUpResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid topUpId, CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new GetTopUpQuery(topUpId), cancellationToken);
        return result.ToActionResult(this);
    }
}
