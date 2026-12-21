using Accounting.Application.IntegrationEvents.Consumed;
using Accounting.Application.UseCases.Posting;
using Accounting.Domain.Accounts;
using Accounting.Domain.Journal;
using Accounting.Domain.Monetary;
using Accounting.Domain.SeedWork;
using static Accounting.Domain.Accounts.ChartOfAccounts;

namespace Accounting.Application.UnitTests;

/// <summary>
/// Every consumed event's translation into the command (the posting policy's lines with the event's ids), and the
/// command's idempotency and ordering. The policies themselves are tested in Accounting.Domain.UnitTests.
/// </summary>
public sealed class PostingTests : IDisposable
{
    private static readonly Guid Alice = Guid.NewGuid();
    private static readonly Guid Bob = Guid.NewGuid();

    private readonly InMemoryLedger _ledger = new();

    public void Dispose() => _ledger.Dispose();

    private static (string Account, EntrySide Side, long Amount, Guid? Wallet)[] Lines(RecordAccountingEventCommand command) =>
        [.. command.Posting!.Lines.Select(line => (line.AccountCode, line.Side, line.Amount, line.WalletId))];

    [Fact]
    public void Top_up_debits_card_clearing_and_credits_the_wallet_and_keeps_the_reported_balance()
    {
        var e = new WalletToppedUpIntegrationEvent(Alice, Guid.NewGuid(), Guid.NewGuid(), 50_000, "BDT", 80_000);
        var command = AccountingEventTranslator.For(e, e.EventId);

        Assert.Equal((EntryKind.TopUp, e.TopUpId, "BDT"), (command.Posting!.Kind, command.Posting.SourceId, command.Posting.Currency.Code));
        Assert.Equal([(CardClearing, EntrySide.Debit, 50_000L, (Guid?)null), (CustomerWallets, EntrySide.Credit, 50_000L, Alice)], Lines(command));
        Assert.Equal(new WalletBalanceReportDraft(e.TopUpId, Alice, Money.Create(80_000, "BDT")), command.BalanceReport);
        Assert.Equal(e.OccurredOnUtc, command.OccurredOn);
    }

    [Fact]
    public void Transfer_events_move_money_between_the_two_sub_ledgers()
    {
        var transferId = Guid.NewGuid();
        var requested = AccountingEventTranslator.For(new TransferScreeningRequestedIntegrationEvent(transferId, Alice, Guid.NewGuid(), Bob, Guid.NewGuid(), 1_000, "BDT"), Guid.NewGuid());
        var completed = AccountingEventTranslator.For(new TransferCompletedIntegrationEvent(transferId, Alice, Guid.NewGuid(), Bob, Guid.NewGuid(), 1_000, "BDT"), Guid.NewGuid());
        var rejected = AccountingEventTranslator.For(new TransferRejectedIntegrationEvent(transferId, Alice, Guid.NewGuid(), 1_000, "BDT", "amount-over-limit"), Guid.NewGuid());

        Assert.Equal([(CustomerWallets, EntrySide.Debit, 1_000L, (Guid?)Alice), (CustomerHolds, EntrySide.Credit, 1_000L, Alice)], Lines(requested));
        Assert.Equal([(CustomerHolds, EntrySide.Debit, 1_000L, (Guid?)Alice), (CustomerWallets, EntrySide.Credit, 1_000L, Bob)], Lines(completed));
        Assert.Equal([(CustomerHolds, EntrySide.Debit, 1_000L, (Guid?)Alice), (CustomerWallets, EntrySide.Credit, 1_000L, Alice)], Lines(rejected));
        Assert.Equal([EntryKind.TransferHold, EntryKind.TransferCompleted, EntryKind.TransferReleased],
            new[] { requested, completed, rejected }.Select(c => c.Posting!.Kind));
        Assert.All(new[] { requested, completed, rejected }, c => Assert.Equal(transferId, c.Posting!.SourceId));
    }

    [Fact]
    public void Withdrawal_events_hold_capture_or_release_and_payout_events_carry_no_entry()
    {
        var withdrawalId = Guid.NewGuid();
        var requested = AccountingEventTranslator.For(new PayoutRequestedIntegrationEvent(withdrawalId, Alice, 2_000, "BDT"), Guid.NewGuid());
        var completed = AccountingEventTranslator.For(new WithdrawalCompletedIntegrationEvent(withdrawalId, Alice, Guid.NewGuid(), 2_000, "BDT"), Guid.NewGuid());
        var failed = AccountingEventTranslator.For(new WithdrawalFailedIntegrationEvent(withdrawalId, Alice, Guid.NewGuid(), 2_000, "BDT", "bank-declined"), Guid.NewGuid());
        var succeeded = AccountingEventTranslator.For(new PayoutSucceededIntegrationEvent(Guid.NewGuid(), withdrawalId, 1), Guid.NewGuid());
        var payoutFailed = AccountingEventTranslator.For(new PayoutFailedIntegrationEvent(Guid.NewGuid(), withdrawalId, 5, "attempts-exhausted"), Guid.NewGuid());

        Assert.Equal([(CustomerWallets, EntrySide.Debit, 2_000L, (Guid?)Alice), (CustomerHolds, EntrySide.Credit, 2_000L, Alice)], Lines(requested));
        Assert.Equal([(CustomerHolds, EntrySide.Debit, 2_000L, (Guid?)Alice), (PayoutClearing, EntrySide.Credit, 2_000L, null)], Lines(completed));
        Assert.Equal([(CustomerHolds, EntrySide.Debit, 2_000L, (Guid?)Alice), (CustomerWallets, EntrySide.Credit, 2_000L, Alice)], Lines(failed));
        Assert.Null(succeeded.Posting);
        Assert.Equal(new PayoutOutcomeDraft(withdrawalId, succeeded.PayoutOutcome!.PayoutId, true, null), succeeded.PayoutOutcome);
        Assert.Null(payoutFailed.Posting);
        Assert.Equal("attempts-exhausted", payoutFailed.PayoutOutcome!.ReasonCode);
        Assert.Null(payoutFailed.SettleWithdrawalId);
        Assert.All(new[] { requested, completed, failed, succeeded }, c => Assert.Equal(withdrawalId, c.SettleWithdrawalId));
    }

    [Fact]
    public void An_amount_or_currency_the_domain_refuses_fails_the_translation()
    {
        Assert.Throws<DomainException>(() =>
            AccountingEventTranslator.For(new WalletToppedUpIntegrationEvent(Alice, Guid.NewGuid(), Guid.NewGuid(), 100, "bdt", 100), Guid.NewGuid()));
        Assert.Throws<DomainException>(() =>
            AccountingEventTranslator.For(new PayoutRequestedIntegrationEvent(Guid.NewGuid(), Alice, -5, "BDT"), Guid.NewGuid()));
    }

    [Fact]
    public async Task The_same_fact_under_a_new_event_id_posts_nothing()
    {
        var topUpId = Guid.NewGuid();
        var first = new WalletToppedUpIntegrationEvent(Alice, Guid.NewGuid(), topUpId, 5_000, "BDT", 5_000);
        // Republished: same top-up, new event id (the inbox would not catch it).
        var republished = new WalletToppedUpIntegrationEvent(Alice, Guid.NewGuid(), topUpId, 5_000, "BDT", 5_000);

        var posted = await _ledger.RecordAsync(AccountingEventTranslator.For(first, first.EventId));
        var duplicate = await _ledger.RecordAsync(AccountingEventTranslator.For(republished, republished.EventId));

        Assert.Single(posted.Posted);
        Assert.Empty(duplicate.Posted);
        Assert.Single(_ledger.Entries);
        Assert.Single(_ledger.Reports);
        Assert.Equal(1, _ledger.Saves);
    }

    [Fact]
    public async Task A_payout_confirmed_before_its_amount_is_known_is_settled_when_the_withdrawal_arrives()
    {
        var withdrawalId = Guid.NewGuid();
        var payoutId = Guid.NewGuid();
        var succeeded = new PayoutSucceededIntegrationEvent(payoutId, withdrawalId, 1);

        Assert.Empty((await _ledger.RecordAsync(AccountingEventTranslator.For(succeeded, succeeded.EventId))).Posted);
        Assert.Single(_ledger.Outcomes);

        var requested = new PayoutRequestedIntegrationEvent(withdrawalId, Alice, 3_000, "BDT");
        var posted = await _ledger.RecordAsync(AccountingEventTranslator.For(requested, requested.EventId));

        Assert.Equal(2, posted.Posted.Count);
        var bankLeg = Assert.Single(_ledger.Entries, e => e.Kind == EntryKind.PayoutSettled);
        Assert.Equal((withdrawalId, 3_000L, succeeded.EventId, succeeded.OccurredOnUtc),
            (bankLeg.SourceId, bankLeg.Amount, bankLeg.SourceEventId, bankLeg.EffectiveAt));

        // Wallet's capture later: the clearing account nets to zero, the bank leg is not posted twice.
        var completed = new WithdrawalCompletedIntegrationEvent(withdrawalId, Alice, Guid.NewGuid(), 3_000, "BDT");
        Assert.Single((await _ledger.RecordAsync(AccountingEventTranslator.For(completed, completed.EventId))).Posted);
        Assert.Equal(0, _ledger.Net(PayoutClearing));
        Assert.Equal(0, _ledger.Net(CustomerHolds));
        Assert.Equal(-3_000, _ledger.Net(CustomerWallets));
        Assert.Equal(3_000, _ledger.Net(BankSettlement));
    }

    [Fact]
    public async Task Every_order_of_one_withdrawal_ends_in_the_same_ledger()
    {
        var withdrawalId = Guid.NewGuid();
        var events = new List<Func<RecordAccountingEventCommand>>
        {
            () => AccountingEventTranslator.For(new PayoutRequestedIntegrationEvent(withdrawalId, Alice, 4_000, "BDT"), Guid.NewGuid()),
            () => AccountingEventTranslator.For(new PayoutSucceededIntegrationEvent(Guid.NewGuid(), withdrawalId, 2), Guid.NewGuid()),
            () => AccountingEventTranslator.For(new WithdrawalCompletedIntegrationEvent(withdrawalId, Alice, Guid.NewGuid(), 4_000, "BDT"), Guid.NewGuid()),
        };

        foreach (var order in new[] { new[] { 0, 1, 2 }, [0, 2, 1], [1, 0, 2], [1, 2, 0], [2, 0, 1], [2, 1, 0] })
        {
            var ledger = new InMemoryLedger();
            foreach (var index in order)
            {
                await ledger.RecordAsync(events[index]());
            }

            Assert.Equal(3, ledger.Entries.Count);
            Assert.Equal((0L, 0L, 4_000L), (ledger.Net(PayoutClearing), ledger.Net(CustomerHolds), ledger.Net(BankSettlement)));
        }
    }

    [Fact]
    public async Task A_failed_payout_posts_nothing_and_Wallets_release_returns_the_hold()
    {
        var withdrawalId = Guid.NewGuid();
        await _ledger.RecordAsync(AccountingEventTranslator.For(new PayoutRequestedIntegrationEvent(withdrawalId, Alice, 900, "BDT"), Guid.NewGuid()));
        await _ledger.RecordAsync(AccountingEventTranslator.For(new PayoutFailedIntegrationEvent(Guid.NewGuid(), withdrawalId, 1, "bank-declined"), Guid.NewGuid()));
        await _ledger.RecordAsync(AccountingEventTranslator.For(new WithdrawalFailedIntegrationEvent(withdrawalId, Alice, Guid.NewGuid(), 900, "BDT", "bank-declined"), Guid.NewGuid()));

        Assert.Equal([EntryKind.WithdrawalHold, EntryKind.WithdrawalReleased], _ledger.Entries.Select(e => e.Kind));
        Assert.Equal(0, _ledger.Net(CustomerHolds));
        Assert.Equal(0, _ledger.Net(CustomerWallets));
        Assert.False(Assert.Single(_ledger.Outcomes).Succeeded);
    }

    [Fact]
    public async Task A_contradicting_end_of_a_finished_transfer_or_withdrawal_is_ignored()
    {
        var transferId = Guid.NewGuid();
        await _ledger.RecordAsync(AccountingEventTranslator.For(new TransferCompletedIntegrationEvent(transferId, Alice, Guid.NewGuid(), Bob, Guid.NewGuid(), 10, "BDT"), Guid.NewGuid()));
        var late = await _ledger.RecordAsync(AccountingEventTranslator.For(new TransferRejectedIntegrationEvent(transferId, Alice, Guid.NewGuid(), 10, "BDT", "sender-flagged"), Guid.NewGuid()));

        var withdrawalId = Guid.NewGuid();
        await _ledger.RecordAsync(AccountingEventTranslator.For(new WithdrawalFailedIntegrationEvent(withdrawalId, Alice, Guid.NewGuid(), 10, "BDT", "bank-declined"), Guid.NewGuid()));
        var lateCapture = await _ledger.RecordAsync(AccountingEventTranslator.For(new WithdrawalCompletedIntegrationEvent(withdrawalId, Alice, Guid.NewGuid(), 10, "BDT"), Guid.NewGuid()));

        Assert.Empty(late.Posted);
        Assert.Empty(lateCapture.Posted);
        Assert.Equal(2, _ledger.Entries.Count);
    }

    [Fact]
    public async Task A_contradicting_payout_outcome_keeps_the_first()
    {
        var withdrawalId = Guid.NewGuid();
        await _ledger.RecordAsync(AccountingEventTranslator.For(new PayoutFailedIntegrationEvent(Guid.NewGuid(), withdrawalId, 1, "bank-declined"), Guid.NewGuid()));
        await _ledger.RecordAsync(AccountingEventTranslator.For(new PayoutRequestedIntegrationEvent(withdrawalId, Alice, 10, "BDT"), Guid.NewGuid()));
        await _ledger.RecordAsync(AccountingEventTranslator.For(new PayoutSucceededIntegrationEvent(Guid.NewGuid(), withdrawalId, 2), Guid.NewGuid()));

        Assert.False(Assert.Single(_ledger.Outcomes).Succeeded);
        Assert.DoesNotContain(_ledger.Entries, e => e.Kind == EntryKind.PayoutSettled);
    }

    [Fact]
    public async Task The_storyline_balances_and_every_wallets_sub_ledger_matches_Wallet()
    {
        // Alice tops up 1,000 BDT; sends Bob 300 (cleared) and 600 (flagged); withdraws 200 (paid) and 100 (failed).
        var topUp = new WalletToppedUpIntegrationEvent(Alice, Guid.NewGuid(), Guid.NewGuid(), 100_000, "BDT", 100_000);
        var t1 = Guid.NewGuid();
        var t2 = Guid.NewGuid();
        var w1 = Guid.NewGuid();
        var w2 = Guid.NewGuid();
        RecordAccountingEventCommand[] storyline =
        [
            AccountingEventTranslator.For(topUp, topUp.EventId),
            AccountingEventTranslator.For(new TransferScreeningRequestedIntegrationEvent(t1, Alice, Guid.NewGuid(), Bob, Guid.NewGuid(), 30_000, "BDT"), Guid.NewGuid()),
            AccountingEventTranslator.For(new TransferCompletedIntegrationEvent(t1, Alice, Guid.NewGuid(), Bob, Guid.NewGuid(), 30_000, "BDT"), Guid.NewGuid()),
            AccountingEventTranslator.For(new TransferScreeningRequestedIntegrationEvent(t2, Alice, Guid.NewGuid(), Bob, Guid.NewGuid(), 60_000, "BDT"), Guid.NewGuid()),
            AccountingEventTranslator.For(new TransferRejectedIntegrationEvent(t2, Alice, Guid.NewGuid(), 60_000, "BDT", "amount-over-limit"), Guid.NewGuid()),
            AccountingEventTranslator.For(new PayoutRequestedIntegrationEvent(w1, Alice, 20_000, "BDT"), Guid.NewGuid()),
            AccountingEventTranslator.For(new PayoutSucceededIntegrationEvent(Guid.NewGuid(), w1, 1), Guid.NewGuid()),
            AccountingEventTranslator.For(new WithdrawalCompletedIntegrationEvent(w1, Alice, Guid.NewGuid(), 20_000, "BDT"), Guid.NewGuid()),
            AccountingEventTranslator.For(new PayoutRequestedIntegrationEvent(w2, Alice, 10_000, "BDT"), Guid.NewGuid()),
            AccountingEventTranslator.For(new PayoutFailedIntegrationEvent(Guid.NewGuid(), w2, 5, "attempts-exhausted"), Guid.NewGuid()),
            AccountingEventTranslator.For(new WithdrawalFailedIntegrationEvent(w2, Alice, Guid.NewGuid(), 10_000, "BDT", "attempts-exhausted"), Guid.NewGuid()),
        ];

        foreach (var command in storyline)
        {
            await _ledger.RecordAsync(command);
        }

        var lines = _ledger.Entries.SelectMany(e => e.Lines).ToList();
        Assert.Equal(lines.Where(l => l.Side == EntrySide.Debit).Sum(l => l.Amount), lines.Where(l => l.Side == EntrySide.Credit).Sum(l => l.Amount));
        Assert.Equal(50_000, _ledger.WalletTotal(Alice)); // 1,000 − 300 − 200
        Assert.Equal(30_000, _ledger.WalletTotal(Bob));
        Assert.Equal(80_000, _ledger.Net(CustomerWallets));
        Assert.Equal(0, _ledger.Net(CustomerHolds));
        Assert.Equal(0, _ledger.Net(PayoutClearing));
        Assert.Equal(-100_000, _ledger.Net(CardClearing)); // an asset: debit balance 1,000
        Assert.Equal(20_000, _ledger.Net(BankSettlement)); // credit 200: paid out, no inflow event yet
    }
}
