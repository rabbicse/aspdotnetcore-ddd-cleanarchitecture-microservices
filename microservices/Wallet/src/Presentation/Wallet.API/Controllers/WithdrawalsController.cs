using System.ComponentModel.DataAnnotations;
using System.Net.Mime;
using Mehedi.Mediator;
using Microsoft.AspNetCore.Mvc;
using Wallet.API.Http;
using Wallet.Application.UseCases.Withdrawals.Commands;
using Wallet.Application.UseCases.Withdrawals.DTOs;
using Wallet.Application.UseCases.Withdrawals.Queries;

namespace Wallet.API.Controllers;

/// <summary>
/// Withdrawals to a bank account (case 6): an orchestrated saga. The POST places a hold and asks Payout; the bank's
/// answer arrives over Kafka and Wallet.Worker captures or releases the hold. Poll <c>GET /api/withdrawals/{withdrawalId}</c>.
/// </summary>
/// <remarks>
/// With auth on, only the wallet's owner (or a <c>wallet:operate</c> operator) may withdraw, and a withdrawal is
/// visible to the wallet's owner and to operators (microservices/Wallet/docs/api.md, "Auth").
/// </remarks>
[ApiController]
[Route("api/withdrawals")]
public sealed class WithdrawalsController(IMediator mediator) : ControllerBase
{
    /// <summary>
    /// Starts a withdrawal (HTTP 202): in one transaction the money is put on hold, the withdrawal is stored in
    /// <c>PayoutPending</c> and <c>wallet.payout-requested.v1</c> is queued for Payout. The same
    /// <c>Idempotency-Key</c> with the same body returns the first answer (<c>Idempotency-Replayed: true</c>).
    /// </summary>
    /// <response code="202">Accepted; Location points to the withdrawal.</response>
    /// <response code="400">Invalid body or Idempotency-Key.</response>
    /// <response code="403">The wallet is not the caller's, and the caller has no <c>wallet:operate</c>.</response>
    /// <response code="404">The wallet does not exist.</response>
    /// <response code="409">Not enough available balance (nothing was stored), or a concurrent change.</response>
    /// <response code="422">The Idempotency-Key was used before for a different request.</response>
    [HttpPost]
    [Consumes(MediaTypeNames.Application.Json)]
    [ProducesResponseType<WithdrawalAcceptedResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Create(
        [FromBody, Required] CreateWithdrawalRequest request,
        [FromHeader(Name = IdempotencyKeyHeader.Name)] string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!IdempotencyKeyHeader.IsValid(idempotencyKey, ModelState))
        {
            return ValidationProblem(ModelState);
        }

        var result = await mediator.Send(
            new RequestWithdrawalCommand(request.WalletId, request.Amount, request.BankAccountRef ?? string.Empty, idempotencyKey!),
            cancellationToken);

        return result.ToIdempotentActionResult(this, accepted =>
            AcceptedAtAction(nameof(GetById), new { withdrawalId = accepted.WithdrawalId }, accepted));
    }

    /// <summary>Where a withdrawal stands: <c>PayoutPending</c>, <c>Completed</c> or <c>Failed</c> (with Payout's reason code).</summary>
    /// <response code="200">The withdrawal.</response>
    /// <response code="403">The wallet is not the caller's, and the caller is not an operator.</response>
    /// <response code="404">No withdrawal has this id.</response>
    [HttpGet("{withdrawalId:guid}")]
    [ProducesResponseType<WithdrawalResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid withdrawalId, CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new GetWithdrawalQuery(withdrawalId), cancellationToken);
        return result.ToActionResult(this);
    }
}

/// <summary>The body of <c>POST /api/withdrawals</c>.</summary>
/// <param name="WalletId">The wallet to pay out from.</param>
/// <param name="Amount">Minor units (poisha), more than zero.</param>
/// <param name="BankAccountRef">An opaque reference to the customer's registered bank account, at most 64 characters.</param>
public sealed record CreateWithdrawalRequest(Guid WalletId, long Amount, string? BankAccountRef);
