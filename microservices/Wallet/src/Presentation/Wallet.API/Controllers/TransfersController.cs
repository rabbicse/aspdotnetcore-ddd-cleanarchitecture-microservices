using System.ComponentModel.DataAnnotations;
using System.Net.Mime;
using Mehedi.Mediator;
using Microsoft.AspNetCore.Mvc;
using Wallet.API.Http;
using Wallet.Application.UseCases.Transfers.Commands;
using Wallet.Application.UseCases.Transfers.DTOs;
using Wallet.Application.UseCases.Transfers.Queries;

namespace Wallet.API.Controllers;

/// <summary>
/// P2P transfers (cases 4 and 5): an orchestrated saga. The POST places a hold and asks Screening; the answer arrives
/// over Kafka and Wallet.Worker posts both wallets or releases the hold. Poll <c>GET /api/transfers/{transferId}</c>.
/// </summary>
/// <remarks>
/// With auth on, only the sender wallet's owner (or a <c>wallet:operate</c> operator) may start a transfer, and a
/// transfer is visible to the owners of both wallets and to operators (microservices/Wallet/docs/api.md, "Auth").
/// </remarks>
[ApiController]
[Route("api/transfers")]
public sealed class TransfersController(IMediator mediator) : ControllerBase
{
    /// <summary>
    /// Starts a transfer (HTTP 202): in one transaction the sender's money is put on hold, the transfer is stored in
    /// <c>Screening</c> and <c>wallet.transfer-screening-requested.v1</c> is queued for Screening. The same
    /// <c>Idempotency-Key</c> with the same body returns the first answer (<c>Idempotency-Replayed: true</c>).
    /// </summary>
    /// <response code="202">Accepted; Location points to the transfer.</response>
    /// <response code="400">Invalid body (same wallet, amount not above zero) or Idempotency-Key.</response>
    /// <response code="403">The sender's wallet is not the caller's, and the caller has no <c>wallet:operate</c>.</response>
    /// <response code="404">The sender's or the recipient's wallet does not exist.</response>
    /// <response code="409">Not enough available balance (nothing was stored), or a concurrent change. </response>
    /// <response code="422">The Idempotency-Key was used before for a different request.</response>
    [HttpPost]
    [Consumes(MediaTypeNames.Application.Json)]
    [ProducesResponseType<TransferAcceptedResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Create(
        [FromBody, Required] CreateTransferRequest request,
        [FromHeader(Name = IdempotencyKeyHeader.Name)] string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!IdempotencyKeyHeader.IsValid(idempotencyKey, ModelState))
        {
            return ValidationProblem(ModelState);
        }

        var result = await mediator.Send(
            new RequestTransferCommand(request.FromWalletId, request.ToWalletId, request.Amount, idempotencyKey!),
            cancellationToken);

        return result.ToIdempotentActionResult(this, accepted =>
            AcceptedAtAction(nameof(GetById), new { transferId = accepted.TransferId }, accepted));
    }

    /// <summary>Where a transfer stands: <c>Screening</c>, <c>Completed</c> or <c>Rejected</c> (with Screening's reason code).</summary>
    /// <response code="200">The transfer.</response>
    /// <response code="403">Neither wallet is the caller's, and the caller is not an operator.</response>
    /// <response code="404">No transfer has this id.</response>
    [HttpGet("{transferId:guid}")]
    [ProducesResponseType<TransferResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid transferId, CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new GetTransferQuery(transferId), cancellationToken);
        return result.ToActionResult(this);
    }
}

/// <summary>The body of <c>POST /api/transfers</c>.</summary>
/// <param name="FromWalletId">The sender's wallet.</param>
/// <param name="ToWalletId">The recipient's wallet (another one).</param>
/// <param name="Amount">Minor units (poisha), more than zero.</param>
public sealed record CreateTransferRequest(Guid FromWalletId, Guid ToWalletId, long Amount);
