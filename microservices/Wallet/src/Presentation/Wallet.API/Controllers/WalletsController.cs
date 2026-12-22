using System.ComponentModel.DataAnnotations;
using System.Net.Mime;
using Mehedi.Application.SharedKernel.Enums;
using Mehedi.Mediator;
using Microsoft.AspNetCore.Mvc;
using Wallet.API.Http;
using Wallet.Application.UseCases.Activity;
using Wallet.Application.UseCases.Activity.Queries;
using Wallet.Application.UseCases.TopUps.Commands;
using Wallet.Application.UseCases.TopUps.DTOs;
using Wallet.Application.UseCases.Transfers.DTOs;
using Wallet.Application.UseCases.Transfers.Queries;
using Wallet.Application.UseCases.Wallets.DTOs;
using Wallet.Application.UseCases.Wallets.Queries;
using Wallet.Application.UseCases.Withdrawals.DTOs;
using Wallet.Application.UseCases.Withdrawals.Queries;

namespace Wallet.API.Controllers;

/// <summary>
/// Wallets, their ledger, their transfer and withdrawal history, and top-ups (case 3; a top-up's state is <c>GET /api/top-ups/{topUpId}</c>, TopUpsController). Wallets are opened by Wallet.Worker when KYC verifies a customer
/// (case 1); there is no endpoint to open one. Amounts are long minor units (poisha) of BDT.
/// </summary>
/// <remarks>
/// With auth on, every endpoint needs a Chabi access token (docs/identity.md), and a wallet is for its owner (the
/// token's <c>sub</c> that registered the customer in KYC) and operators only: <c>wallet:read</c> to read any wallet,
/// <c>wallet:operate</c> to also top one up. Anyone else gets 403 (microservices/Wallet/docs/api.md, "Auth").
/// </remarks>
[ApiController]
[Route("api/wallets")]
public sealed class WalletsController(IMediator mediator) : ControllerBase
{
    /// <summary>
    /// The wallet of a customer. Its owner and operators get the whole wallet (WalletResponse); any other signed-in
    /// caller gets only <c>{ walletId, customerId, currency }</c>, enough to send the customer a transfer.
    /// </summary>
    /// <param name="customerId">The customer's id in KYC.</param>
    /// <param name="cancellationToken">Aborted when the client disconnects.</param>
    /// <response code="200">The customer's wallet (whole, or the summary).</response>
    /// <response code="400">customerId is missing or empty.</response>
    /// <response code="404">The customer has no wallet (not verified yet, or unknown).</response>
    [HttpGet]
    [ProducesResponseType<WalletResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetByCustomer([FromQuery, Required] Guid? customerId, CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new GetWalletByCustomerQuery(customerId ?? Guid.Empty), cancellationToken);
        return result.ToActionResult(this, lookup => lookup.Wallet is { } wallet ? Ok(wallet) : Ok(lookup.Summary));
    }

    /// <summary>
    /// The caller's own wallet: the one whose owner is the token's <c>sub</c>. It opens when KYC verifies the customer
    /// the caller registered; until then (and with auth off, where there is no user) the answer is 404.
    /// </summary>
    /// <response code="200">The caller's wallet.</response>
    /// <response code="404">The caller has no wallet (yet).</response>
    [HttpGet("me")]
    [ProducesResponseType<WalletResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetMine(CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new GetMyWalletQuery(), cancellationToken);
        return result.ToActionResult(this);
    }

    /// <summary>A wallet: balance, available balance (balance minus open holds) and version.</summary>
    /// <response code="200">The wallet.</response>
    /// <response code="403">The wallet is not the caller's, and the caller is not an operator.</response>
    /// <response code="404">No wallet has this id.</response>
    [HttpGet("{walletId:guid}")]
    [ProducesResponseType<WalletResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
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
    /// <response code="403">The wallet is not the caller's, and the caller is not an operator.</response>
    /// <response code="404">No wallet has this id.</response>
    [HttpGet("{walletId:guid}/ledger")]
    [ProducesResponseType<IReadOnlyList<LedgerEntryResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetLedger(
        Guid walletId, [FromQuery] int limit = GetLedgerQuery.DefaultLimit, CancellationToken cancellationToken = default)
    {
        var result = await mediator.Send(new GetLedgerQuery(walletId, limit), cancellationToken);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// The wallet's transfers, sent and received, newest first (then by id): the history clients show. A transfer the
    /// wallet sent has <c>fromWalletId</c> = walletId; one it received has <c>toWalletId</c> = walletId. Paged with
    /// <c>limit</c> and <c>offset</c>; a page shorter than <c>limit</c> is the last.
    /// </summary>
    /// <param name="walletId">The wallet.</param>
    /// <param name="limit">How many transfers, 1 to 500 (default 50).</param>
    /// <param name="offset">How many of the newest to skip (default 0).</param>
    /// <param name="cancellationToken">Aborted when the client disconnects.</param>
    /// <response code="200">The transfers (possibly none).</response>
    /// <response code="400">limit or offset is out of range.</response>
    /// <response code="403">The wallet is not the caller's, and the caller is not an operator.</response>
    /// <response code="404">No wallet has this id.</response>
    [HttpGet("{walletId:guid}/transfers")]
    [ProducesResponseType<IReadOnlyList<TransferResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetTransfers(
        Guid walletId,
        [FromQuery] int limit = GetLedgerQuery.DefaultLimit,
        [FromQuery] int offset = 0,
        CancellationToken cancellationToken = default)
    {
        var result = await mediator.Send(new GetWalletTransfersQuery(walletId, limit, offset), cancellationToken);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// The wallet's withdrawals, newest first (then by id). Paged with <c>limit</c> and <c>offset</c>; a page shorter
    /// than <c>limit</c> is the last.
    /// </summary>
    /// <param name="walletId">The wallet.</param>
    /// <param name="limit">How many withdrawals, 1 to 500 (default 50).</param>
    /// <param name="offset">How many of the newest to skip (default 0).</param>
    /// <param name="cancellationToken">Aborted when the client disconnects.</param>
    /// <response code="200">The withdrawals (possibly none).</response>
    /// <response code="400">limit or offset is out of range.</response>
    /// <response code="403">The wallet is not the caller's, and the caller is not an operator.</response>
    /// <response code="404">No wallet has this id.</response>
    [HttpGet("{walletId:guid}/withdrawals")]
    [ProducesResponseType<IReadOnlyList<WithdrawalResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetWithdrawals(
        Guid walletId,
        [FromQuery] int limit = GetLedgerQuery.DefaultLimit,
        [FromQuery] int offset = 0,
        CancellationToken cancellationToken = default)
    {
        var result = await mediator.Send(new GetWalletWithdrawalsQuery(walletId, limit, offset), cancellationToken);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// The wallet's activity feed, newest first: opened, top-ups (credited or declined), transfers sent, received or
    /// rejected, withdrawals paid out or failed. A read model on ScyllaDB, projected from <c>wallet.events</c> by
    /// Wallet.Worker: it trails the ledger by the projection's lag (seconds) and does not honour <c>X-Read-After</c>.
    /// Paged by an opaque token: send <c>nextPageState</c> back as <c>pageState</c>; a null <c>nextPageState</c> ends
    /// the feed (a page may hold fewer than <c>limit</c> entries, even none, before the end).
    /// </summary>
    /// <param name="walletId">The wallet.</param>
    /// <param name="limit">How many entries, 1 to 500 (default 50).</param>
    /// <param name="pageState">The previous page's <c>nextPageState</c>; omit for the newest entries.</param>
    /// <param name="cancellationToken">Aborted when the client disconnects.</param>
    /// <response code="200">A page of entries (possibly none) and the next page's token.</response>
    /// <response code="400">limit is out of range, or pageState is not a token of this wallet's feed.</response>
    /// <response code="403">The wallet is not the caller's, and the caller is not an operator.</response>
    /// <response code="404">No wallet has this id.</response>
    /// <response code="503">The feed is turned off on this deployment, or its store cannot be reached.</response>
    [HttpGet("{walletId:guid}/activity")]
    [ProducesResponseType<WalletActivityPageResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> GetActivity(
        Guid walletId,
        [FromQuery] int limit = GetLedgerQuery.DefaultLimit,
        [FromQuery] string? pageState = null,
        CancellationToken cancellationToken = default)
    {
        var result = await mediator.Send(new GetWalletActivityQuery(walletId, limit, pageState), cancellationToken);
        if (result.Status == ResultStatus.Unavailable && result.Errors.Contains(WalletActivityMessages.TurnedOff))
        {
            // Not a passing outage: this deployment runs without the feed (no Retry-After).
            return Problem(
                detail: WalletActivityMessages.TurnedOff,
                statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "The activity feed is turned off.");
        }

        return result.ToActionResult(this);
    }

    /// <summary>
    /// Tops up the wallet from a card, asynchronously: one transaction stores the top-up as <c>Pending</c>, the key with
    /// this answer and the card charge request (<c>wallet.card-charge-requested.v1</c>, to the card gateway in Partners
    /// through Kafka). The wallet is credited when the gateway approves; follow <c>GET /api/top-ups/{topUpId}</c> (the
    /// <c>Location</c>) or Realtime. Repeating the request with the same <c>Idempotency-Key</c> returns the first
    /// response with <c>Idempotency-Replayed: true</c> and changes nothing.
    /// </summary>
    /// <param name="walletId">The wallet to credit.</param>
    /// <param name="request">The amount, 1 to 100,000,000 minor units.</param>
    /// <param name="idempotencyKey">Required, 1 to 200 characters; a new one for every new top-up.</param>
    /// <param name="cancellationToken">Aborted when the client disconnects.</param>
    /// <response code="202">Accepted, waiting for the card gateway (or replayed).</response>
    /// <response code="400">The amount or the Idempotency-Key is missing or out of range.</response>
    /// <response code="403">The wallet is not the caller's, and the caller has no <c>wallet:operate</c>.</response>
    /// <response code="404">No wallet has this id.</response>
    /// <response code="409">A request with the same key was stored at the same moment. Retry with the same key.</response>
    /// <response code="422">The Idempotency-Key was used before for a different request.</response>
    [HttpPost("{walletId:guid}/top-ups")]
    [Consumes(MediaTypeNames.Application.Json)]
    [ProducesResponseType<TopUpAcceptedResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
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

        return result.ToIdempotentActionResult(this, accepted =>
            Accepted(new Uri($"/api/top-ups/{accepted.TopUpId}", UriKind.Relative), accepted));
    }
}

/// <summary>The body of <c>POST /api/wallets/{walletId}/top-ups</c>.</summary>
/// <param name="Amount">Minor units (poisha), 1 to 100,000,000.</param>
public sealed record TopUpRequest(long Amount);
