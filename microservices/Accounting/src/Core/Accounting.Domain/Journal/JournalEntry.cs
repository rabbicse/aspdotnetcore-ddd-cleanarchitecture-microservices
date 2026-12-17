using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Accounting.Domain.Accounts;
using Accounting.Domain.SeedWork;

namespace Accounting.Domain.Journal;

/// <summary>
/// A balanced, immutable journal entry of the general ledger: the sole authority on what may be posted.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Balanced: at least two lines, every amount positive, debits equal credits. The database checks it again
/// (a deferred constraint trigger), so no other code path can write an unbalanced entry.</item>
/// <item>One currency per entry; accounts from the <see cref="ChartOfAccounts"/>; customer accounts name a wallet,
/// the others never do.</item>
/// <item>Append-only: there is no method that changes an entry. A mistake is corrected by <see cref="Reverse"/>, a new
/// entry with the sides swapped. The database rejects UPDATE, DELETE and TRUNCATE.</item>
/// <item>Its id is derived from its business key (kind + source id, <see cref="IdFor"/>), so the same fact always
/// gets the same id, and the unique key (kind, source id) lets a fact be posted once.</item>
/// </list>
/// </remarks>
public sealed partial class JournalEntry : AggregateRoot<Guid>
{
    public const int MaxDescriptionLength = 200;
    public const int MaxNameLength = 100;

    private readonly List<JournalLine> _lines = [];

    /// <summary>For EF Core.</summary>
    private JournalEntry()
    {
        Kind = string.Empty;
        Currency = string.Empty;
        SourceEvent = string.Empty;
        Description = string.Empty;
        PostedBy = string.Empty;
    }

    private JournalEntry(
        Guid id, string kind, Guid sourceId, string sourceEvent, Guid? sourceEventId, string currency, long amount,
        DateTime effectiveAt, DateTime recordedAt, string description, string postedBy, Guid? reversesEntryId) : base(id)
    {
        Kind = kind;
        SourceId = sourceId;
        SourceEvent = sourceEvent;
        SourceEventId = sourceEventId;
        Currency = currency;
        Amount = amount;
        EffectiveAt = effectiveAt;
        RecordedAt = recordedAt;
        Description = description;
        PostedBy = postedBy;
        ReversesEntryId = reversesEntryId;
    }

    /// <summary>What the entry records (<see cref="EntryKind"/>).</summary>
    public string Kind { get; private set; }

    /// <summary>The business id it is about: top-up, transfer or withdrawal id; for a reversal, the reversed entry (its lines keep the original business id).</summary>
    public Guid SourceId { get; private set; }

    /// <summary>The event (wire name) it was posted from, or <c>operator</c> for a reversal.</summary>
    public string SourceEvent { get; private set; }

    /// <summary>The event's id (the first delivery that posted it); <see langword="null"/> for a reversal.</summary>
    public Guid? SourceEventId { get; private set; }

    /// <summary>ISO 4217, upper case (BDT today).</summary>
    public string Currency { get; private set; }

    /// <summary>The entry's size: the sum of its debits (= the sum of its credits), minor units.</summary>
    public long Amount { get; private set; }

    /// <summary>The business time (the event's <c>occurred-on</c>); "as of" queries go by it.</summary>
    public DateTime EffectiveAt { get; private set; }

    /// <summary>When the ledger recorded it.</summary>
    public DateTime RecordedAt { get; private set; }

    public string Description { get; private set; }

    /// <summary><c>system</c> for entries posted from events; the operator's subject (a pseudonymous id) for a reversal.</summary>
    public string PostedBy { get; private set; }

    /// <summary>The entry this one reverses, if it is a reversal.</summary>
    public Guid? ReversesEntryId { get; private set; }

    public IReadOnlyList<JournalLine> Lines => _lines.AsReadOnly();

    /// <summary>The stable id of the entry of <paramref name="kind"/> about <paramref name="sourceId"/>: a UUID version 8
    /// from the first 16 bytes of SHA-256("journal-entry:" kind ":" sourceId).</summary>
    public static Guid IdFor(string kind, Guid sourceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(Encoding.UTF8.GetBytes($"journal-entry:{kind}:{sourceId:D}"), hash);
        var bytes = hash[..16];
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x80); // version 8
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // RFC 9562 variant
        return new Guid(bytes, bigEndian: true);
    }

    /// <summary>Posts a balanced entry from an event.</summary>
    /// <exception cref="DomainException">The entry breaks a rule (see the remarks of <see cref="JournalEntry"/>).</exception>
    public static JournalEntry Post(
        string kind, Guid sourceId, string sourceEvent, Guid? sourceEventId, string currency, DateTime effectiveAt,
        DateTime recordedAt, string description, IReadOnlyList<LineDraft> lines)
    {
        if (kind == EntryKind.Reversal)
        {
            throw new DomainException("A reversal is posted with Reverse, not Post.");
        }

        return Create(kind, sourceId, sourceEvent, sourceEventId, currency, effectiveAt, recordedAt, description, "system", null, sourceId, lines);
    }

    /// <summary>
    /// The correcting entry: every line again with debit and credit swapped, effective when the correction is made.
    /// An entry is reversed at most once (the reversal's business key is the reversed entry's id).
    /// </summary>
    /// <exception cref="DomainException">This entry is itself a reversal, or the reason or operator is blank.</exception>
    public JournalEntry Reverse(string reason, string postedBy, DateTime now)
    {
        if (Kind == EntryKind.Reversal)
        {
            throw new DomainException("A reversal cannot be reversed; post the correcting entry instead.");
        }

        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > MaxDescriptionLength)
        {
            throw new DomainException($"A reversal needs a reason of 1 to {MaxDescriptionLength} characters.");
        }

        var swapped = _lines
            .Select(line => new LineDraft(
                line.AccountCode, line.Side == EntrySide.Debit ? EntrySide.Credit : EntrySide.Debit, line.Amount, line.WalletId))
            .ToList();

        // The lines keep the reversed entry's business id, so open items (holds, payout clearing) net out per transfer or
        // withdrawal.
        return Create(EntryKind.Reversal, Id, "operator", null, Currency, now, now, reason.Trim(), postedBy, Id, SourceId, swapped);
    }

    private static JournalEntry Create(
        string kind, Guid sourceId, string sourceEvent, Guid? sourceEventId, string currency, DateTime effectiveAt,
        DateTime recordedAt, string description, string postedBy, Guid? reversesEntryId, Guid lineSourceId, IReadOnlyList<LineDraft> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);

        if (!EntryKind.IsKnown(kind))
        {
            throw new DomainException($"Unknown entry kind '{kind}'.");
        }

        if (sourceId == Guid.Empty)
        {
            throw new DomainException("An entry needs the id of what it is about.");
        }

        if (string.IsNullOrWhiteSpace(sourceEvent) || sourceEvent.Length > MaxNameLength)
        {
            throw new DomainException("An entry needs the name of what it was posted from.");
        }

        if (string.IsNullOrWhiteSpace(postedBy) || postedBy.Length > MaxNameLength)
        {
            throw new DomainException("An entry needs who posted it.");
        }

        if (currency is null || !CurrencyCode().IsMatch(currency))
        {
            throw new DomainException($"'{currency}' is not an ISO 4217 currency code.");
        }

        if (lines.Count < 2)
        {
            throw new DomainException("An entry needs at least two lines.");
        }

        long debits = 0, credits = 0;
        foreach (var line in lines)
        {
            ArgumentNullException.ThrowIfNull(line);
            if (ChartOfAccounts.Find(line.AccountCode) is null)
            {
                throw new DomainException($"Account '{line.AccountCode}' is not in the chart of accounts.");
            }

            if (line.Amount <= 0)
            {
                throw new DomainException("Every line's amount must be more than zero.");
            }

            var customer = ChartOfAccounts.IsCustomerAccount(line.AccountCode);
            if (customer && (line.WalletId is null || line.WalletId == Guid.Empty))
            {
                throw new DomainException($"A line on '{line.AccountCode}' must name the wallet.");
            }

            if (!customer && line.WalletId is not null)
            {
                throw new DomainException($"A line on '{line.AccountCode}' cannot name a wallet.");
            }

            checked
            {
                if (line.Side == EntrySide.Debit)
                {
                    debits += line.Amount;
                }
                else
                {
                    credits += line.Amount;
                }
            }
        }

        if (debits != credits)
        {
            throw new DomainException($"The entry does not balance: debits {debits}, credits {credits}.");
        }

        var effective = Utc(effectiveAt);
        var entry = new JournalEntry(
            IdFor(kind, sourceId), kind, sourceId, sourceEvent, sourceEventId, currency, debits, effective, Utc(recordedAt),
            Truncate(description), postedBy, reversesEntryId);

        var number = 1;
        foreach (var line in lines)
        {
            entry._lines.Add(new JournalLine(entry.Id, number++, line, currency, effective, lineSourceId));
        }

        return entry;
    }

    private static DateTime Utc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };

    private static string Truncate(string? text)
    {
        var value = text?.Trim() ?? string.Empty;
        return value.Length <= MaxDescriptionLength ? value : value[..MaxDescriptionLength];
    }

    protected override Guid GenerateNewId() => Guid.CreateVersion7();

    [GeneratedRegex("^[A-Z]{3}$")]
    private static partial Regex CurrencyCode();
}
