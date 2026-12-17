using Accounting.Application.Abstractions;
using Accounting.Domain.Journal;
using Accounting.Domain.Settlements;
using Mehedi.Core.SharedKernel;
using Mehedi.Mediator;
using Microsoft.Extensions.Logging;

namespace Accounting.Application.UseCases.Posting;

/// <summary>An entry to post from an event: its business key (kind + source id), currency, text and lines.</summary>
/// <param name="ConflictsWith">Kinds that end the same transfer or withdrawal the other way: if one is posted, this
/// event contradicts a finished fact and is ignored with a warning.</param>
public sealed record PostingDraft(
    string Kind, Guid SourceId, string Currency, string Description, IReadOnlyList<LineDraft> Lines,
    IReadOnlyList<string>? ConflictsWith = null);

public sealed record WalletBalanceReportDraft(Guid TopUpId, Guid WalletId, long Balance, string Currency);

public sealed record PayoutOutcomeDraft(Guid WithdrawalId, Guid PayoutId, bool Succeeded, string? ReasonCode);

/// <summary>
/// Records one consumed event in the ledger, in one transaction (the inbox's): its entry (if it has one), the wallet
/// balance Wallet reported (top-ups), Payout's outcome (payout results), and the bank leg of a confirmed payout as
/// soon as both its outcome and its amount are known.
/// </summary>
/// <remarks>Idempotent on business state, whatever the event id: an entry whose business key is posted, a balance
/// report or an outcome already recorded is a no-op. Events can arrive in any order (four topics): every rule posts on
/// its own, and the bank leg waits for whichever of the payout result or Wallet's withdrawal events comes last.</remarks>
public sealed record RecordAccountingEventCommand(
    string EventName,
    Guid EventId,
    DateTime OccurredOn,
    PostingDraft? Posting = null,
    WalletBalanceReportDraft? BalanceReport = null,
    PayoutOutcomeDraft? PayoutOutcome = null,
    Guid? SettleWithdrawalId = null) : IRequest<RecordAccountingEventResult>;

/// <param name="Posted">The entries this event posted (none on a duplicate).</param>
public sealed record RecordAccountingEventResult(IReadOnlyList<Guid> Posted);

public sealed partial class RecordAccountingEventCommandHandler(
    IJournalRepository journal,
    ISettlementRepository settlements,
    IUnitOfWork unitOfWork,
    TimeProvider clock,
    ILogger<RecordAccountingEventCommandHandler> logger)
    : IRequestHandler<RecordAccountingEventCommand, RecordAccountingEventResult>
{
    public async Task<RecordAccountingEventResult> Handle(RecordAccountingEventCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = clock.GetUtcNow().UtcDateTime;
        var posted = new List<JournalEntry>();
        var changed = false;

        if (request.Posting is { } draft && await ShouldPostAsync(draft, request, cancellationToken).ConfigureAwait(false))
        {
            posted.Add(Post(draft, request.EventName, request.EventId, request.OccurredOn, now));
        }

        if (request.BalanceReport is { } report
            && !await settlements.BalanceReportExistsAsync(report.TopUpId, cancellationToken).ConfigureAwait(false))
        {
            settlements.Add(WalletBalanceReport.Record(report.TopUpId, report.WalletId, report.Balance, report.Currency, request.OccurredOn));
            changed = true;
        }

        PayoutOutcome? outcome = null;
        if (request.PayoutOutcome is { } result)
        {
            outcome = await settlements.FindPayoutOutcomeAsync(result.WithdrawalId, cancellationToken).ConfigureAwait(false);
            if (outcome is null)
            {
                outcome = PayoutOutcome.Record(result.WithdrawalId, result.PayoutId, result.Succeeded, result.ReasonCode,
                    request.EventId, request.OccurredOn, now);
                settlements.Add(outcome);
                changed = true;
            }
            else if (outcome.Succeeded != result.Succeeded)
            {
                LogContradictingOutcome(logger, result.WithdrawalId, outcome.Succeeded, result.Succeeded);
            }
        }

        if (request.SettleWithdrawalId is { } withdrawalId)
        {
            var settlement = await SettleAsync(withdrawalId, outcome, posted, now, cancellationToken).ConfigureAwait(false);
            if (settlement is not null)
            {
                posted.Add(settlement);
            }
        }

        if (posted.Count > 0 || changed)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return new RecordAccountingEventResult([.. posted.Select(entry => entry.Id)]);
    }

    private async Task<bool> ShouldPostAsync(PostingDraft draft, RecordAccountingEventCommand request, CancellationToken cancellationToken)
    {
        if (await journal.ExistsAsync(draft.Kind, draft.SourceId, cancellationToken).ConfigureAwait(false))
        {
            LogDuplicate(logger, request.EventName, request.EventId, draft.Kind, draft.SourceId);
            return false;
        }

        foreach (var other in draft.ConflictsWith ?? [])
        {
            if (await journal.ExistsAsync(other, draft.SourceId, cancellationToken).ConfigureAwait(false))
            {
                LogContradiction(logger, request.EventName, request.EventId, draft.SourceId, other);
                return false;
            }
        }

        return true;
    }

    private JournalEntry Post(PostingDraft draft, string eventName, Guid? eventId, DateTime effectiveAt, DateTime now)
    {
        var entry = JournalEntry.Post(draft.Kind, draft.SourceId, eventName, eventId, draft.Currency, effectiveAt, now,
            draft.Description, draft.Lines);
        journal.Add(entry);
        LogPosted(logger, entry.Id, entry.Kind, entry.SourceId, entry.Amount, entry.Currency);
        return entry;
    }

    /// <summary>
    /// Posts the bank leg of a withdrawal once Payout confirmed it and the amount is known (from this event's entry or
    /// an earlier one of the same withdrawal). Until then the confirmed outcome waits; the reconciliation lists it.
    /// </summary>
    private async Task<JournalEntry?> SettleAsync(
        Guid withdrawalId, PayoutOutcome? outcome, List<JournalEntry> postedNow, DateTime now, CancellationToken cancellationToken)
    {
        outcome ??= await settlements.FindPayoutOutcomeAsync(withdrawalId, cancellationToken).ConfigureAwait(false);
        if (outcome is not { Succeeded: true }
            || await journal.ExistsAsync(EntryKind.PayoutSettled, withdrawalId, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var source = postedNow.FirstOrDefault(entry => entry.SourceId == withdrawalId && EntryKind.WithdrawalKinds.Contains(entry.Kind))
            ?? await journal.FindBySourceAsync(withdrawalId, EntryKind.WithdrawalKinds, cancellationToken).ConfigureAwait(false);
        if (source is null)
        {
            LogParked(logger, withdrawalId);
            return null;
        }

        var draft = PostingRules.PayoutSettlement(withdrawalId, source.Amount, source.Currency);
        return Post(draft, "payout.succeeded.v1", outcome.EventId, outcome.OccurredAt, now);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Posted entry {EntryId} ({Kind} {SourceId}): {Amount} {Currency}")]
    private static partial void LogPosted(ILogger logger, Guid entryId, string kind, Guid sourceId, long amount, string currency);

    [LoggerMessage(Level = LogLevel.Information, Message = "{EventName} {EventId}: entry {Kind} {SourceId} is already posted; nothing to do")]
    private static partial void LogDuplicate(ILogger logger, string eventName, Guid eventId, string kind, Guid sourceId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{EventName} {EventId} contradicts {SourceId}, which is already finished as {OtherKind}; ignored")]
    private static partial void LogContradiction(ILogger logger, string eventName, Guid eventId, Guid sourceId, string otherKind);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Payout outcome for withdrawal {WithdrawalId} contradicts the recorded one (recorded succeeded: {Recorded}, new: {New}); ignored")]
    private static partial void LogContradictingOutcome(ILogger logger, Guid withdrawalId, bool recorded, bool @new);

    [LoggerMessage(Level = LogLevel.Information, Message = "Payout of withdrawal {WithdrawalId} confirmed before its amount is known; the bank leg waits for Wallet's withdrawal events")]
    private static partial void LogParked(ILogger logger, Guid withdrawalId);
}
