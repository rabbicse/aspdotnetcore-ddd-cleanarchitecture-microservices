using Accounting.Domain.Accounts;

namespace Accounting.Application.UseCases.Reports;

/// <summary>Builds the reports from the totals and items the queries return. Pure, so unit-tested without a database.</summary>
public static class LedgerReports
{
    /// <summary>Every account of the chart, per currency it has entries in (an empty ledger shows zeros in the chart's
    /// <see cref="ChartOfAccounts.FunctionalCurrency"/>).</summary>
    public static IReadOnlyList<AccountBalanceDto> Balances(IReadOnlyList<AccountTotals> totals)
    {
        ArgumentNullException.ThrowIfNull(totals);
        var currencies = totals.Select(total => total.Currency).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (currencies.Count == 0)
        {
            currencies.Add(ChartOfAccounts.FunctionalCurrency.Code);
        }

        return
        [
            .. from currency in currencies
               from account in ChartOfAccounts.All
               let total = totals.FirstOrDefault(t => t.AccountCode == account.Code && t.Currency == currency)
               let debits = total?.Debits ?? 0
               let credits = total?.Credits ?? 0
               orderby currency, account.Number
               select new AccountBalanceDto(account.Code, account.Number, account.Name, account.Type.ToString(), currency,
                   debits, credits, account.BalanceOf(debits, credits)),
        ];
    }

    public static TrialBalanceDto TrialBalance(DateTime? asOf, IReadOnlyList<AccountTotals> totals)
    {
        var accounts = Balances(totals);
        var perCurrency = accounts
            .GroupBy(account => account.Currency)
            .Select(group =>
            {
                var debits = group.Sum(account => account.Debits);
                var credits = group.Sum(account => account.Credits);
                return new CurrencyTotalsDto(group.Key, debits, credits, debits == credits);
            })
            .ToList();
        return new TrialBalanceDto(asOf, accounts, perCurrency, perCurrency.All(total => total.Balanced));
    }

    public static ReconciliationDto Reconciliation(
        DateTime now,
        IReadOnlyList<AccountTotals> totals,
        IReadOnlyList<WalletBalanceComparison> wallets,
        IReadOnlyList<OpenItem> payoutClearing,
        IReadOnlyList<OpenItem> holds,
        IReadOnlyList<UnsettledPayout> unsettled,
        IReadOnlyList<OutcomeContradiction> contradictions)
    {
        ArgumentNullException.ThrowIfNull(wallets);
        ArgumentNullException.ThrowIfNull(payoutClearing);
        ArgumentNullException.ThrowIfNull(holds);
        ArgumentNullException.ThrowIfNull(unsettled);
        ArgumentNullException.ThrowIfNull(contradictions);

        var trialBalance = TrialBalance(null, totals);
        var mismatches = wallets
            .Where(wallet => wallet.Difference != 0)
            .Select(wallet => new WalletMismatchDto(wallet.WalletId, wallet.TopUpId, wallet.AsOf, wallet.Currency,
                wallet.ReportedBalance, wallet.LedgerBalance, wallet.Difference))
            .ToList();

        // payout-clearing is a liability: a credit balance means Wallet captured the withdrawal and the bank's
        // confirmation has not been posted; a debit balance means the bank paid and Wallet has not captured (yet).
        var clearing = payoutClearing
            .Select(item => new PayoutClearingItemDto(item.SourceId, item.Currency, Math.Abs(item.Net),
                item.Net > 0 ? "captured-by-wallet-not-confirmed-by-bank" : "paid-by-bank-not-captured-by-wallet", item.Since))
            .ToList();

        var openHolds = holds.Select(item => new OpenHoldDto(item.SourceId, item.WalletId, item.Currency, item.Net, item.Since)).ToList();

        var clean = trialBalance.Balanced && mismatches.Count == 0 && contradictions.Count == 0;
        return new ReconciliationDto(now, clean, trialBalance, new WalletCheckDto(wallets.Count, mismatches), clearing,
            unsettled, contradictions, openHolds);
    }
}
