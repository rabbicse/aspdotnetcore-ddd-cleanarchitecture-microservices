using System.ComponentModel.DataAnnotations;
using System.Net.Mime;
using Mehedi.Mediator;
using Microsoft.AspNetCore.Mvc;
using Wallet.API.Http;
using Wallet.Application.UseCases.Wallets.Commands;
using Wallet.Application.UseCases.Wallets.DTOs;
using Wallet.Application.UseCases.Wallets.Queries;

namespace Wallet.API.Controllers;

/// <summary>
/// Wallets, their ledger and top-ups (case 3). Wallets are opened by Wallet.Worker when KYC verifies a customer
/// (case 1); there is no endpoint to open one. Amounts are long minor units (poisha) of BDT.
/// </summary>
/// <remarks>
/// With auth on, every endpoint needs a Chabi access token (docs/identity.md). TODO(wallet): ownership. The token's
/// <c>sub</c> is not yet matched to the wallet's customer, so any authenticated caller can read or top up any wallet
/// (the same known gap as KYC; see microservices/Wallet/docs/api.md).
/// </remarks>
[ApiController]
[Route("api/wallets")]
public sealed class WalletsController(IMediator mediator) : ControllerBase
{
    /// <summary>The wallet of a customer.</summary>
    /// <param name="customerId">The customer's id in KYC.</param>
    /// <param name="cancellationToken">Aborted when the client disconnects.</param>
    /// <response code="200">The customer's wallet.</response>
    /// <response code="400">customerId is missing or empty.</response>
    /// <response code="404">The customer has no wallet (not verified yet, or unknown).</response>
    [HttpGet]
    [ProducesResponseType<WalletResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetByCustomer([FromQuery, Required] Guid? customerId, CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new GetWalletByCustomerQuery(customerId ?? Guid.Empty), cancellationToken);
        return result.ToActionResult(this);
    }

    /// <summary>A wallet: balance, available balance (balance minus open holds) and version.</summary>
    /// <response code="200">The wallet.</response>
    /// <response code="404">No wallet has this id.</response>
    [HttpGet("{walletId:guid}")]
    [ProducesResponseType<WalletResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid walletId, CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new GetWalletQuery(walletId), cancellationToken);
        return result.ToActionResult(this);
    }

    /// <summary>The wallet's ledger lines, newest first. Amounts are signed: credits positive, debits negative.</summary>
    /// <param name="walletId">The wallet.</param>
    /// <param name="limit">How many lines, 1 to 500 (default 50).</param>
    /// <param name="cancellationToken">Aborted when the client disconnects.</param>
    /// <response code="200">The lines (possibly none).</response>
    /// <response code="400">limit is out of range.</response>
    /// <response code="404">No wallet has this id.</response>
    [HttpGet("{walletId:guid}/ledger")]
    [ProducesResponseType<IReadOnlyList<LedgerEntryResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetLedger(
        Guid walletId, [FromQuery] int limit = GetLedgerQuery.DefaultLimit, CancellationToken cancellationToken = default)
    {
        var result = await mediator.Send(new GetLedgerQuery(walletId, limit), cancellationToken);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// Tops up the wallet from a card (the fake gateway always approves) in one transaction: credit, ledger, idempotency
    /// key and <c>wallet.topped-up.v1</c>. Repeating the request with the same <c>Idempotency-Key</c> returns the first
    /// response with <c>Idempotency-Replayed: true</c> and changes nothing.
    /// </summary>
    /// <param name="walletId">The wallet to credit.</param>
    /// <param name="request">The amount, 1 to 100,000,000 minor units.</param>
    /// <param name="idempotencyKey">Required, 1 to 200 characters; a new one for every new top-up.</param>
    /// <param name="cancellationToken">Aborted when the client disconnects.</param>
    /// <response code="201">Credited (or replayed).</response>
    /// <response code="400">The amount or the Idempotency-Key is missing or out of range.</response>
    /// <response code="404">No wallet has this id.</response>
    /// <response code="409">Another request changed the wallet at the same moment, or is using the same key. Retry.</response>
    /// <response code="422">The Idempotency-Key was used before for a different request.</response>
    [HttpPost("{walletId:guid}/top-ups")]
    [Consumes(MediaTypeNames.Application.Json)]
    [ProducesResponseType<TopUpResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> TopUp(
        Guid walletId,
        [FromBody, Required] TopUpRequest request,
        [FromHeader(Name = IdempotencyKeyHeader.Name)] string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!IdempotencyKeyHeader.IsValid(idempotencyKey, ModelState))
        {
            return ValidationProblem(ModelState);
        }

        var result = await mediator.Send(new TopUpWalletCommand(walletId, request.Amount, idempotencyKey!), cancellationToken);

        return result.ToIdempotentActionResult(this, topUp =>
            Created(new Uri($"/api/wallets/{topUp.WalletId}", UriKind.Relative), topUp));
    }
}

/// <summary>The body of <c>POST /api/wallets/{walletId}/top-ups</c>.</summary>
/// <param name="Amount">Minor units (poisha), 1 to 100,000,000.</param>
public sealed record TopUpRequest(long Amount);
