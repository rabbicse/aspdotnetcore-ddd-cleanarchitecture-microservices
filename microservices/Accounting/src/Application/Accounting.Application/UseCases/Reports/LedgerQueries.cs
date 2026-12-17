using Accounting.Domain.Accounts;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Mediator;

namespace Accounting.Application.UseCases.Reports;

/// <summary>The chart of accounts.</summary>
public sealed record GetChartOfAccountsQuery : IRequest<IReadOnlyList<AccountDto>>;

/// <summary>Every account's balance as of a time (or now).</summary>
public sealed record GetBalancesQuery(DateTime? AsOf) : IRequest<BalancesDto>;

/// <summary>One account's balance as of a time (or now), per currency.</summary>
public sealed record GetAccountBalanceQuery(string Code, DateTime? AsOf) : IRequest<Result<IReadOnlyList<AccountBalanceDto>>>;

/// <summary>The trial balance: every account's debits and credits, and whether they agree per currency.</summary>
public sealed record GetTrialBalanceQuery(DateTime? AsOf) : IRequest<TrialBalanceDto>;

public sealed record GetJournalEntryQuery(Guid EntryId) : IRequest<Result<JournalEntryDto>>;

public sealed record ListJournalEntriesQuery(JournalEntryFilter Filter) : IRequest<PagedDto<JournalEntryDto>>;

/// <summary>The reconciliation report (<see cref="ReconciliationDto"/>), computed now.</summary>
public sealed record GetReconciliationQuery : IRequest<ReconciliationDto>;

public sealed class LedgerQueryHandlers(IAccountingQueries queries, TimeProvider clock) :
    IRequestHandler<GetChartOfAccountsQuery, IReadOnlyList<AccountDto>>,
    IRequestHandler<GetBalancesQuery, BalancesDto>,
    IRequestHandler<GetAccountBalanceQuery, Result<IReadOnlyList<AccountBalanceDto>>>,
    IRequestHandler<GetTrialBalanceQuery, TrialBalanceDto>,
    IRequestHandler<GetJournalEntryQuery, Result<JournalEntryDto>>,
    IRequestHandler<ListJournalEntriesQuery, PagedDto<JournalEntryDto>>,
    IRequestHandler<GetReconciliationQuery, ReconciliationDto>
{
    /// <summary>The most items each list of the reconciliation report shows.</summary>
    public const int ReportLimit = 100;

    public Task<IReadOnlyList<AccountDto>> Handle(GetChartOfAccountsQuery request, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<AccountDto>>([.. ChartOfAccounts.All.Select(account => new AccountDto(
            account.Code, account.Number, account.Name, account.Type.ToString(), account.NormalSide.ToString(), account.Description))]);

    public async Task<BalancesDto> Handle(GetBalancesQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var totals = await queries.AccountTotalsAsync(request.AsOf, cancellationToken).ConfigureAwait(false);
        return new BalancesDto(request.AsOf, LedgerReports.Balances(totals));
    }

    public async Task<Result<IReadOnlyList<AccountBalanceDto>>> Handle(GetAccountBalanceQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (ChartOfAccounts.Find(request.Code) is null)
        {
            return Result<IReadOnlyList<AccountBalanceDto>>.NotFound($"No account '{request.Code}' in the chart of accounts.");
        }

        var totals = await queries.AccountTotalsAsync(request.AsOf, cancellationToken).ConfigureAwait(false);
        return Result<IReadOnlyList<AccountBalanceDto>>.Success(
            [.. LedgerReports.Balances(totals).Where(balance => balance.Code == request.Code)]);
    }

    public async Task<TrialBalanceDto> Handle(GetTrialBalanceQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var totals = await queries.AccountTotalsAsync(request.AsOf, cancellationToken).ConfigureAwait(false);
        return LedgerReports.TrialBalance(request.AsOf, totals);
    }

    public async Task<Result<JournalEntryDto>> Handle(GetJournalEntryQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var entry = await queries.GetEntryAsync(request.EntryId, cancellationToken).ConfigureAwait(false);
        return entry is null
            ? Result<JournalEntryDto>.NotFound($"No journal entry {request.EntryId}.")
            : Result<JournalEntryDto>.Success(entry);
    }

    public Task<PagedDto<JournalEntryDto>> Handle(ListJournalEntriesQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        return queries.ListEntriesAsync(request.Filter, cancellationToken);
    }

    public async Task<ReconciliationDto> Handle(GetReconciliationQuery request, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var totals = await queries.AccountTotalsAsync(null, cancellationToken).ConfigureAwait(false);
        var wallets = await queries.CompareWalletBalancesAsync(cancellationToken).ConfigureAwait(false);
        var clearing = await queries.OpenItemsAsync(ChartOfAccounts.PayoutClearing, ReportLimit, cancellationToken).ConfigureAwait(false);
        var holds = await queries.OpenItemsAsync(ChartOfAccounts.CustomerHolds, ReportLimit, cancellationToken).ConfigureAwait(false);
        var unsettled = await queries.UnsettledPayoutsAsync(ReportLimit, cancellationToken).ConfigureAwait(false);
        var contradictions = await queries.OutcomeContradictionsAsync(ReportLimit, cancellationToken).ConfigureAwait(false);
        return LedgerReports.Reconciliation(now, totals, wallets, clearing, holds, unsettled, contradictions);
    }
}
