namespace Accounting.Domain.Accounts;

/// <summary>What an account is: which side of the balance sheet it sits on decides its normal balance.</summary>
public enum AccountType
{
    /// <summary>What the business owns or is owed (normal balance: debit).</summary>
    Asset,

    /// <summary>What the business owes, here mostly to customers (normal balance: credit).</summary>
    Liability,
}

/// <summary>The side of a journal line.</summary>
public enum EntrySide
{
    Debit,
    Credit,
}

/// <summary>
/// One account of the chart of accounts (<see cref="ChartOfAccounts"/>). Accounts are reference data: seeded by the
/// migration, never created or changed at run time.
/// </summary>
public sealed class Account
{
    /// <summary>For EF Core.</summary>
    private Account()
    {
        Code = string.Empty;
        Name = string.Empty;
        Description = string.Empty;
    }

    public Account(string code, int number, string name, AccountType type, string description)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Code = code;
        Number = number;
        Name = name;
        Type = type;
        Description = description ?? string.Empty;
    }

    /// <summary>The stable key used in journal lines and URLs (<c>customer-wallets</c>).</summary>
    public string Code { get; private set; }

    /// <summary>The classic account number, for ordering (1xxx assets, 2xxx liabilities).</summary>
    public int Number { get; private set; }

    public string Name { get; private set; }

    public AccountType Type { get; private set; }

    public string Description { get; private set; }

    /// <summary>The side on which the account's balance is positive: debit for assets, credit for liabilities.</summary>
    public EntrySide NormalSide => Type == AccountType.Asset ? EntrySide.Debit : EntrySide.Credit;

    /// <summary>The balance on the account's normal side from its debit and credit totals.</summary>
    public long BalanceOf(long debits, long credits) => NormalSide == EntrySide.Debit ? debits - credits : credits - debits;
}
