using Accounting.Domain.Monetary;

namespace Accounting.Domain.Accounts;

/// <summary>
/// The general ledger's chart of accounts. Small on purpose: it has an account only where today's events carry the
/// amounts to post to it (no fee or revenue accounts: no event carries a fee).
/// </summary>
public static class ChartOfAccounts
{
    /// <summary>
    /// The ledger's functional currency: the one its accounts are kept and reported in when nothing says otherwise (an
    /// empty ledger's balances and trial balance show it). Entries still carry their own currency.
    /// </summary>
    public static Currency FunctionalCurrency { get; } = Currency.Create("BDT");

    /// <summary>Money the card gateway owes us for approved top-ups. Its settlement to the bank is not an event yet.</summary>
    public const string CardClearing = "card-clearing";

    /// <summary>Our settlement account at the bank; confirmed payouts leave from it.</summary>
    public const string BankSettlement = "bank-settlement";

    /// <summary>What we owe customers and they can spend: the sum of all wallets' available balances.</summary>
    public const string CustomerWallets = "customer-wallets";

    /// <summary>Customer money on hold while a transfer is screened or a withdrawal waits for the bank.</summary>
    public const string CustomerHolds = "customer-holds";

    /// <summary>
    /// Clearing between Wallet (it captured a withdrawal's hold) and Payout (the bank confirmed the payout). Zero when the
    /// two agree; a balance left on one withdrawal is a reconciliation item.
    /// </summary>
    public const string PayoutClearing = "payout-clearing";

    public static IReadOnlyList<Account> All { get; } =
    [
        new(CardClearing, 1100, "Card clearing", AccountType.Asset,
            "Due from the card gateway for approved top-ups, until it settles to the bank."),
        new(BankSettlement, 1200, "Bank settlement", AccountType.Asset,
            "The settlement account at the bank; confirmed payouts are paid from it."),
        new(CustomerWallets, 2100, "Customer wallets", AccountType.Liability,
            "Owed to customers: the available balances of all wallets."),
        new(CustomerHolds, 2110, "Customer holds", AccountType.Liability,
            "Owed to customers but on hold: transfers in screening, withdrawals waiting for the bank."),
        new(PayoutClearing, 2200, "Payout clearing", AccountType.Liability,
            "Withdrawals Wallet has captured against payouts the bank has confirmed; zero when both sides agree."),
    ];

    /// <summary>The account with <paramref name="code"/>, or <see langword="null"/>.</summary>
    public static Account? Find(string? code) => All.FirstOrDefault(account => account.Code == code);

    /// <summary>Whether a line of a customer's sub-ledger (wallet id required) may post to <paramref name="code"/>.</summary>
    public static bool IsCustomerAccount(string code) => code is CustomerWallets or CustomerHolds;
}
