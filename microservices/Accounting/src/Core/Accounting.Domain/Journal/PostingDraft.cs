using Accounting.Domain.Monetary;

namespace Accounting.Domain.Journal;

/// <summary>
/// An entry about to be posted, as <see cref="PostingPolicy"/> drafts it: its business key (kind + source id), currency,
/// text and lines. <see cref="JournalEntry.Post(PostingDraft, string, Guid?, DateTime, DateTime)"/> checks and posts it.
/// </summary>
public sealed record PostingDraft(EntryKind Kind, Guid SourceId, Currency Currency, string Description, IReadOnlyList<LineDraft> Lines);

/// <summary>What <see cref="PostingPolicy.Decide"/> says about a draft, given the entries already posted about its source.</summary>
public enum PostingVerdict
{
    /// <summary>Post it.</summary>
    Post,

    /// <summary>The entry of this kind and source is posted already (a redelivery, or the same fact republished).</summary>
    AlreadyPosted,

    /// <summary>The transfer or withdrawal already ended the other way; this draft contradicts a finished fact.</summary>
    Contradicted,
}

/// <param name="FinishedAs">For <see cref="PostingVerdict.Contradicted"/>: the kind the source already ended with.</param>
public sealed record PostingDecision(PostingVerdict Verdict, EntryKind? FinishedAs = null);

/// <summary>
/// Outcomes that end one transfer or withdrawal and exclude each other: at most one of <see cref="Kinds"/> is posted per
/// source id. The database enforces it too, with a filtered unique index per group (named after <see cref="Name"/>).
/// </summary>
public sealed record ExclusiveOutcome(string Name, IReadOnlyList<EntryKind> Kinds);
