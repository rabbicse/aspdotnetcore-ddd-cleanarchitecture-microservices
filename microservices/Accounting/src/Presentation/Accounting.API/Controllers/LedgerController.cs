using Accounting.API.Http;
using Accounting.Application.UseCases.Journal;
using Accounting.Application.UseCases.Reports;
using Accounting.Infrastructure.Authentication;
using Mehedi.Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Accounting.API.Controllers;

/// <summary>
/// The general ledger for operators: chart of accounts, balances, journal, trial balance and reconciliation (all
/// <c>accounting:read</c>), and the one correction, reversing an entry (<c>accounting:adjust</c>). Times are UTC;
/// <c>asOf</c> filters by the entries' business time (the events' <c>occurred-on</c>). Amounts are minor units.
/// </summary>
[ApiController]
[Route("api")]
[Authorize(Policy = AuthenticationExtensions.ReadPermission)]
public sealed class LedgerController(IMediator mediator) : ControllerBase
{
    /// <summary>The chart of accounts.</summary>
    [HttpGet("accounts")]
    [ProducesResponseType<IReadOnlyList<AccountDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Accounts(CancellationToken cancellationToken) =>
        Ok(await mediator.Send(new GetChartOfAccountsQuery(), cancellationToken).ConfigureAwait(false));

    /// <summary>One account's balance (per currency) as of a time, or now.</summary>
    [HttpGet("accounts/{code}/balance")]
    [ProducesResponseType<IReadOnlyList<AccountBalanceDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> AccountBalance(string code, [FromQuery] DateTime? asOf, CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new GetAccountBalanceQuery(code, asOf), cancellationToken).ConfigureAwait(false);
        return result.ToActionResult(this);
    }

    /// <summary>Every account's balance as of a time, or now.</summary>
    [HttpGet("balances")]
    [ProducesResponseType<BalancesDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Balances([FromQuery] DateTime? asOf, CancellationToken cancellationToken) =>
        Ok(await mediator.Send(new GetBalancesQuery(asOf), cancellationToken).ConfigureAwait(false));

    /// <summary>The trial balance: debits and credits per account, and whether they agree per currency.</summary>
    [HttpGet("trial-balance")]
    [ProducesResponseType<TrialBalanceDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> TrialBalance([FromQuery] DateTime? asOf, CancellationToken cancellationToken) =>
        Ok(await mediator.Send(new GetTrialBalanceQuery(asOf), cancellationToken).ConfigureAwait(false));

    /// <summary>The reconciliation report, computed now.</summary>
    [HttpGet("reconciliation")]
    [ProducesResponseType<ReconciliationDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Reconciliation(CancellationToken cancellationToken) =>
        Ok(await mediator.Send(new GetReconciliationQuery(), cancellationToken).ConfigureAwait(false));

    /// <summary>Journal entries, newest first: <c>?kind=&amp;account=&amp;walletId=&amp;sourceId=&amp;from=&amp;to=&amp;page=1&amp;pageSize=50</c>.</summary>
    [HttpGet("journal-entries")]
    [ProducesResponseType<PagedDto<JournalEntryDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Entries(
        [FromQuery] string? kind,
        [FromQuery] string? account,
        [FromQuery] Guid? walletId,
        [FromQuery] Guid? sourceId,
        [FromQuery] DateTime? from,
        [FromQuery] DateTime? to,
        CancellationToken cancellationToken,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50)
    {
        var filter = new JournalEntryFilter(kind, account, walletId, sourceId, from, to, page, pageSize);
        return Ok(await mediator.Send(new ListJournalEntriesQuery(filter), cancellationToken).ConfigureAwait(false));
    }

    /// <summary>One journal entry with its lines.</summary>
    [HttpGet("journal-entries/{entryId:guid}")]
    [ProducesResponseType<JournalEntryDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Entry(Guid entryId, CancellationToken cancellationToken)
    {
        var result = await mediator.Send(new GetJournalEntryQuery(entryId), cancellationToken).ConfigureAwait(false);
        return result.ToActionResult(this);
    }

    /// <summary>
    /// Reverses an entry (body <c>{"reason": "…"}</c>): <c>201</c> with the new reversal, or <c>200</c> with the existing
    /// one if the entry was reversed before (idempotent by state, so no <c>Idempotency-Key</c> is needed). A reversal
    /// cannot be reversed (<c>409</c>).
    /// </summary>
    [HttpPost("journal-entries/{entryId:guid}/reversal")]
    [Authorize(Policy = AuthenticationExtensions.AdjustPermission)]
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
            ? CreatedAtAction(nameof(Entry), new { entryId = reversed.Reversal.Id }, reversed.Reversal)
            : Ok(reversed.Reversal));
    }
}

/// <summary>Body of <c>POST /api/journal-entries/{id}/reversal</c>.</summary>
public sealed record ReverseEntryRequest(string? Reason);
