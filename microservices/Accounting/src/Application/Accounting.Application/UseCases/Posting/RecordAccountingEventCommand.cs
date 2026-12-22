using Accounting.Domain.Journal;
using Accounting.Domain.Monetary;
using Accounting.Domain.Settlements;
using Mehedi.Core.SharedKernel;
using Mehedi.Mediator;
using Microsoft.Extensions.Logging;

namespace Accounting.Application.UseCases.Posting;

/// <param name="Balance">Wallet's balance after the top-up (holds included).</param>
public sealed record WalletBalanceReportDraft(Guid TopUpId, Guid WalletId, Money Balance);

public sealed record PayoutOutcomeDraft(Guid WithdrawalId, Guid PayoutId, bool Succeeded, string? ReasonCode);

/// <summary>
/// Records one consumed event in the ledger, in one transaction (the inbox's): its entry (if it has one), the wallet
/// balance Wallet reported (top-ups), Payout's outcome (payout results), and the bank leg of a confirmed payout as
/// soon as both its outcome and its amount are known.
/// </summary>
/// <remarks>Idempotent on business state, whatever the event id: an entry whose business key is posted, a balance
/// report or an outcome already recorded is a no-op. Events can arrive in any order (four topics): every rule posts on
/// its own, and the bank leg waits for whichever of the payout result or Wallet's withdrawal events comes last.</remarks>
/// <param name="Posting">The entry <see cref="PostingPolicy"/> drafted for the event, if it posts one.</param>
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

/// <summary>
/// Loads what the domain decides on, asks it, saves the answer. <see cref="PostingPolicy.Decide"/> says whether the
/// draft is posted (not a duplicate, not contradicting a finished transfer or withdrawal); <see cref="SettlementPolicy"/>
/// says whether the withdrawal's bank leg is due. The handler makes no accounting decision of its own.
/// </summary>
public sealed partial class RecordAccountingEventCommandHandler(
    IJournalRepository journal,
    ISettlementRepository settlements,
    IUnitOfWork unitOfWork,
    TimeProvider clock,
    ILogger<RecordAccountingEventCommandHandler> logger)
    : IRequestHandler<RecordAccountingEventCommand, RecordAccountingEventResult>
{
    /// <summary>The event the bank leg is posted from: Payout's confirmation (its id and time).</summary>
    public const string PayoutSucceededEvent = "payout.succeeded.v1";

    public async Task<RecordAccountingEventResult> Handle(RecordAccountingEventCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = clock.GetUtcNow().UtcDateTime;
        var posted = new List<JournalEntry>();
        var changed = false;

        // The saved entries about the posting's source; for a withdrawal event, also the entries the settlement needs.
        IReadOnlyList<JournalEntry> sourceEntries = [];
        if (request.Posting is { } draft)
        {
            sourceEntries = await journal.FindBySourceAsync(draft.SourceId, cancellationToken).ConfigureAwait(false);
            var decision = PostingPolicy.Decide(draft, sourceEntries);
            switch (decision.Verdict)
            {
                case PostingVerdict.Post:
                    posted.Add(Post(draft, request.EventName, request.EventId, request.OccurredOn, now));
                    break;
                case PostingVerdict.AlreadyPosted:
                    LogDuplicate(logger, request.EventName, request.EventId, draft.Kind.Code, draft.SourceId);
                    break;
                case PostingVerdict.Contradicted:
                    LogContradiction(logger, request.EventName, request.EventId, draft.SourceId, decision.FinishedAs?.Code);
                    break;
            }
        }

        if (request.BalanceReport is { } report
            && !await settlements.BalanceReportExistsAsync(report.TopUpId, cancellationToken).ConfigureAwait(false))
        {
            settlements.Add(WalletBalanceReport.Record(report.TopUpId, report.WalletId, report.Balance, request.OccurredOn));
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
            else if (outcome.Contradicts(result.Succeeded))
            {
                LogContradictingOutcome(logger, result.WithdrawalId, outcome.Succeeded, result.Succeeded);
            }
        }

        if (request.SettleWithdrawalId is { } withdrawalId)
        {
            outcome ??= await settlements.FindPayoutOutcomeAsync(withdrawalId, cancellationToken).ConfigureAwait(false);
            var saved = request.Posting?.SourceId == withdrawalId
                ? sourceEntries
                : await journal.FindBySourceAsync(withdrawalId, cancellationToken).ConfigureAwait(false);

            // Entries posted by this event come first: they are not saved yet.
            var settlement = SettlementPolicy.Decide(withdrawalId, outcome, [.. posted, .. saved]);
            if (settlement.BankLeg is { } bankLeg)
            {
                posted.Add(Post(bankLeg.Draft, PayoutSucceededEvent, bankLeg.ConfirmationEventId, bankLeg.ConfirmedAt, now));
            }
            else if (settlement.Status == SettlementStatus.AwaitingAmount)
            {
                LogParked(logger, withdrawalId);
            }
        }

        if (posted.Count > 0 || changed)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return new RecordAccountingEventResult([.. posted.Select(entry => entry.Id)]);
    }

    private JournalEntry Post(PostingDraft draft, string eventName, Guid? eventId, DateTime effectiveAt, DateTime now)
    {
        var entry = JournalEntry.Post(draft, eventName, eventId, effectiveAt, now);
        journal.Add(entry);
        LogPosted(logger, entry.Id, entry.Kind.Code, entry.SourceId, entry.Amount, entry.Currency.Code);
        return entry;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Posted entry {EntryId} ({Kind} {SourceId}): {Amount} {Currency}")]
    private static partial void LogPosted(ILogger logger, Guid entryId, string kind, Guid sourceId, long amount, string currency);

    [LoggerMessage(Level = LogLevel.Information, Message = "{EventName} {EventId}: entry {Kind} {SourceId} is already posted; nothing to do")]
    private static partial void LogDuplicate(ILogger logger, string eventName, Guid eventId, string kind, Guid sourceId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{EventName} {EventId} contradicts {SourceId}, which is already finished as {OtherKind}; ignored")]
    private static partial void LogContradiction(ILogger logger, string eventName, Guid eventId, Guid sourceId, string? otherKind);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Payout outcome for withdrawal {WithdrawalId} contradicts the recorded one (recorded succeeded: {Recorded}, new: {New}); ignored")]
    private static partial void LogContradictingOutcome(ILogger logger, Guid withdrawalId, bool recorded, bool @new);

    [LoggerMessage(Level = LogLevel.Information, Message = "Payout of withdrawal {WithdrawalId} confirmed before its amount is known; the bank leg waits for Wallet's withdrawal events")]
    private static partial void LogParked(ILogger logger, Guid withdrawalId);
}
