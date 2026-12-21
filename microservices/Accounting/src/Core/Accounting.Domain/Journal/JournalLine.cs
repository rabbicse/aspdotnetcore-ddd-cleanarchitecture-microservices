using Accounting.Domain.Accounts;
using Accounting.Domain.Monetary;

namespace Accounting.Domain.Journal;

/// <summary>A line of a journal entry about to be posted: account, side, amount and, for a customer account, the wallet.</summary>
public sealed record LineDraft(string AccountCode, EntrySide Side, long Amount, Guid? WalletId = null)
{
    public static LineDraft Debit(string accountCode, long amount, Guid? walletId = null) =>
        new(accountCode, EntrySide.Debit, amount, walletId);

    public static LineDraft Credit(string accountCode, long amount, Guid? walletId = null) =>
        new(accountCode, EntrySide.Credit, amount, walletId);
}

/// <summary>
/// One line of a posted journal entry. Immutable. It repeats the entry's currency, effective time and source id, so
/// balances, sub-ledgers and open items are read from the lines alone.
/// </summary>
public sealed class JournalLine
{
    /// <summary>For EF Core.</summary>
    private JournalLine()
    {
        AccountCode = string.Empty;
        Currency = null!;
    }

    internal JournalLine(Guid entryId, int lineNumber, LineDraft draft, Currency currency, DateTime effectiveAt, Guid sourceId)
    {
        EntryId = entryId;
        LineNumber = lineNumber;
        AccountCode = draft.AccountCode;
        Side = draft.Side;
        Amount = draft.Amount;
        WalletId = draft.WalletId;
        Currency = currency;
        EffectiveAt = effectiveAt;
        SourceId = sourceId;
    }

    public Guid EntryId { get; private set; }

    /// <summary>1, 2, … within the entry.</summary>
    public int LineNumber { get; private set; }

    public string AccountCode { get; private set; }

    public EntrySide Side { get; private set; }

    /// <summary>Minor units (poisha), always positive; the side says which way it moves the account.</summary>
    public long Amount { get; private set; }

    /// <summary>The wallet of a customer account's line (its sub-ledger); <see langword="null"/> on the other accounts.</summary>
    public Guid? WalletId { get; private set; }

    public Currency Currency { get; private set; }

    public DateTime EffectiveAt { get; private set; }

    public Guid SourceId { get; private set; }

    /// <summary>The amount signed for a credit-normal account: credits positive, debits negative.</summary>
    public long CreditMinusDebit => Side == EntrySide.Credit ? Amount : -Amount;
}
