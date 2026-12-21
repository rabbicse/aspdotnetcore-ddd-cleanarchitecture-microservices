using System.Net;
using System.Net.Http.Json;
using Accounting.Application.IntegrationEvents.Consumed;
using Accounting.Application.UseCases.Posting;
using Accounting.Application.UseCases.Reports;
using Accounting.Domain.Journal;
using Mehedi.Mediator;
using Microsoft.Extensions.DependencyInjection;
using static Accounting.Domain.Accounts.ChartOfAccounts;

namespace Accounting.API.Tests;

/// <summary>The ledger's HTTP API over SQLite, fed through the same posting command the worker runs.</summary>
public class LedgerApiTests(AccountingAPIFactory factory) : IClassFixture<AccountingAPIFactory>
{
    private async Task RecordAsync(RecordAccountingEventCommand command)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ISender>().Send(command);
    }

    private async Task<(Guid Wallet, Guid TopUp)> TopUpAsync(long amount, long reportedBalance)
    {
        var e = new WalletToppedUpIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), amount, "BDT", reportedBalance);
        await RecordAsync(AccountingEventTranslator.For(e, e.EventId));
        return (e.WalletId, e.TopUpId);
    }

    [Fact]
    public async Task The_chart_of_accounts_is_served()
    {
        using var client = factory.CreateClient();

        var accounts = await client.GetFromJsonAsync<List<AccountDto>>(new Uri("/api/accounts", UriKind.Relative));

        Assert.NotNull(accounts);
        Assert.Equal(All.Select(a => a.Code), accounts.Select(a => a.Code));
        Assert.Equal("Credit", accounts.Single(a => a.Code == CustomerWallets).NormalSide);
    }

    [Fact]
    public async Task A_top_up_shows_in_the_journal_balances_and_a_balanced_trial_balance()
    {
        var (wallet, topUp) = await TopUpAsync(12_345, 12_345);
        using var client = factory.CreateClient();

        var page = await client.GetFromJsonAsync<PagedDto<JournalEntryDto>>(new Uri($"/api/journal-entries?walletId={wallet}", UriKind.Relative));
        var entry = Assert.Single(page!.Items);
        Assert.Equal((EntryKind.TopUp.Code, topUp, 12_345L, "wallet.topped-up.v1"), (entry.Kind, entry.SourceId, entry.Amount, entry.SourceEvent));
        Assert.Equal(JournalEntry.IdFor(EntryKind.TopUp, topUp), entry.Id);

        var one = await client.GetFromJsonAsync<JournalEntryDto>(new Uri($"/api/journal-entries/{entry.Id}", UriKind.Relative));
        Assert.Equal(2, one!.Lines.Count);

        var trial = await client.GetFromJsonAsync<TrialBalanceDto>(new Uri("/api/trial-balance", UriKind.Relative));
        Assert.True(trial!.Balanced);
        Assert.True(trial.Accounts.Single(a => a.Code == CardClearing).Balance >= 12_345);

        var balance = await client.GetFromJsonAsync<List<AccountBalanceDto>>(new Uri($"/api/accounts/{CustomerWallets}/balance", UriKind.Relative));
        Assert.True(Assert.Single(balance!).Balance >= 12_345);
    }

    [Fact]
    public async Task Balances_as_of_a_time_before_an_entry_leave_it_out()
    {
        await TopUpAsync(1, 1);
        using var client = factory.CreateClient();

        var past = await client.GetFromJsonAsync<BalancesDto>(new Uri("/api/balances?asOf=2000-01-01T00:00:00Z", UriKind.Relative));

        Assert.All(past!.Accounts, account => Assert.Equal(0, account.Balance));
        Assert.Equal(All.Count, past.Accounts.Count);
    }

    [Fact]
    public async Task The_journal_filters_by_kind_and_an_unknown_kind_matches_nothing()
    {
        var (_, topUp) = await TopUpAsync(77, 77);
        using var client = factory.CreateClient();

        var topUps = await client.GetFromJsonAsync<PagedDto<JournalEntryDto>>(new Uri($"/api/journal-entries?kind=top-up&sourceId={topUp}", UriKind.Relative));
        var fees = await client.GetFromJsonAsync<PagedDto<JournalEntryDto>>(new Uri("/api/journal-entries?kind=fee", UriKind.Relative));

        Assert.Equal(EntryKind.TopUp.Code, Assert.Single(topUps!.Items).Kind);
        Assert.Equal((0, 0), (fees!.Total, fees.Items.Count));
    }

    [Fact]
    public async Task An_unknown_account_or_entry_is_404()
    {
        using var client = factory.CreateClient();

        using var account = await client.GetAsync(new Uri("/api/accounts/petty-cash/balance", UriKind.Relative));
        using var entry = await client.GetAsync(new Uri($"/api/journal-entries/{Guid.NewGuid()}", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NotFound, account.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, entry.StatusCode);
    }

    [Fact]
    public async Task Reversing_an_entry_is_idempotent_and_a_reversal_cannot_be_reversed()
    {
        var (_, topUp) = await TopUpAsync(500, 500);
        var entryId = JournalEntry.IdFor(EntryKind.TopUp, topUp);
        using var client = factory.CreateClient();
        var path = new Uri($"/api/journal-entries/{entryId}/reversal", UriKind.Relative);

        using var first = await client.PostAsJsonAsync(path, new { reason = "posted against the wrong wallet" });
        using var second = await client.PostAsJsonAsync(path, new { reason = "again" });

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var reversal = await first.Content.ReadFromJsonAsync<JournalEntryDto>();
        var again = await second.Content.ReadFromJsonAsync<JournalEntryDto>();
        Assert.Equal(reversal!.Id, again!.Id);
        // The reversal lives on its own controller; Location still points at the ledger's entry endpoint.
        Assert.Equal($"/api/journal-entries/{reversal.Id}", first.Headers.Location!.AbsolutePath);
        Assert.Equal((EntryKind.Reversal.Code, entryId, "anonymous"), (reversal.Kind, reversal.ReversesEntryId!.Value, reversal.PostedBy));

        var original = await client.GetFromJsonAsync<JournalEntryDto>(new Uri($"/api/journal-entries/{entryId}", UriKind.Relative));
        Assert.Equal(reversal.Id, original!.ReversedByEntryId);

        using var reverseReversal = await client.PostAsJsonAsync(
            new Uri($"/api/journal-entries/{reversal.Id}/reversal", UriKind.Relative), new { reason = "undo" });
        Assert.Equal(HttpStatusCode.Conflict, reverseReversal.StatusCode);

        using var noReason = await client.PostAsJsonAsync(path, new { reason = "" });
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
    }

    [Fact]
    public async Task The_reconciliation_flags_a_wallet_whose_reported_balance_disagrees_and_lists_open_items()
    {
        var (wallet, _) = await TopUpAsync(1_000, reportedBalance: 1_500); // Wallet says 1,500, the ledger knows 1,000
        var withdrawalId = Guid.NewGuid();
        await RecordAsync(AccountingEventTranslator.For(new PayoutRequestedIntegrationEvent(withdrawalId, Guid.NewGuid(), 200, "BDT"), Guid.NewGuid()));
        var paid = new PayoutSucceededIntegrationEvent(Guid.NewGuid(), withdrawalId, 1);
        await RecordAsync(AccountingEventTranslator.For(paid, paid.EventId));
        var parked = new PayoutSucceededIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), 1); // no amount known yet
        await RecordAsync(AccountingEventTranslator.For(parked, parked.EventId));
        using var client = factory.CreateClient();

        var report = await client.GetFromJsonAsync<ReconciliationDto>(new Uri("/api/reconciliation", UriKind.Relative));

        Assert.False(report!.Clean);
        Assert.True(report.TrialBalance.Balanced);
        var mismatch = Assert.Single(report.Wallets.Mismatches, m => m.WalletId == wallet);
        Assert.Equal(-500, mismatch.Difference);
        Assert.Contains(report.PayoutClearing, item => item.WithdrawalId == withdrawalId && item.Status == "paid-by-bank-not-captured-by-wallet");
        Assert.Contains(report.OpenHolds, hold => hold.SourceId == withdrawalId && hold.Amount == 200);
        Assert.Contains(report.UnsettledPayouts, payout => payout.WithdrawalId == parked.WithdrawalId);
    }
}
