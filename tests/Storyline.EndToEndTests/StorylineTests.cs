using System.Net;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Storyline.EndToEndTests;

/// <summary>
/// The digital wallet's six core cases (docs/wallet/README.md), end to end through the running compose stack:
/// KYC, Screening, Wallet, Payout and Notification, linked only by Kafka, and the message sandbox as the customers'
/// inboxes. The tests of one class run one after another, never in parallel, but in no fixed order: each money-moving
/// case funds its own operations and asserts balance changes, not absolute balances.
/// </summary>
[Trait("Category", "E2E")]
public sealed class StorylineTests : IClassFixture<StorylineFixture>
{
    // Amounts are minor units (paisa): 100 = 1 BDT.
    private const long TransferLimit = 5_000_000; // Screening flags transfers over 50,000 BDT

    private readonly StorylineFixture _story;
    private readonly StorylineApi _api;

    public StorylineTests(StorylineFixture story)
    {
        _story = story;
        _api = story.Api;
    }

    // Case 1: register → screened → verified → wallet opened → "welcome" email.
    [StorylineFact]
    public async Task Onboarding_cleared_verifies_the_customers_and_opens_their_wallets()
    {
        Assert.Equal("Verified", _story.AliceDecision.Status);
        Assert.Equal("Verified", _story.BobDecision.Status);

        foreach (var (customerId, wallet) in new[] { (_story.Alice, _story.AliceWallet), (_story.Bob, _story.BobWallet) })
        {
            Assert.NotNull(wallet);
            Assert.Equal(customerId, wallet.CustomerId);
            Assert.Equal("BDT", wallet.Currency);

            await _api.WaitForEmailAsync(customerId, message => message.Subject == "Welcome: your wallet is open", "welcome");

            var screening = await _api.WaitForScreeningAsync(
                $"customerId={customerId}", check => check.CustomerId == customerId, $"the screening check of {customerId}");
            Assert.Equal("Cleared", screening.Status);
        }
    }

    // Case 2: the name is on the sanctions list → KYC rejects → no wallet → "rejected" email.
    [StorylineFact]
    public async Task Onboarding_flagged_rejects_the_customer_and_opens_no_wallet()
    {
        Assert.Equal("Rejected", _story.IvanDecision.Status);

        var screening = await _api.WaitForScreeningAsync(
            $"customerId={_story.Ivan}", check => check.CustomerId == _story.Ivan, $"the screening check of {_story.Ivan}");
        Assert.Equal("Flagged", screening.Status);

        // Wallet opens wallets on kyc.customer-verified.v1 only. Ivan's rejection is decided and the others' wallets
        // are open, so a wallet for him would have shown up by now: check that none does for a while.
        await StorylineApi.StaysTrueAsync(
            async () => await _api.WalletLookupStatusAsync(_story.Ivan) == HttpStatusCode.NotFound,
            TimeSpan.FromSeconds(5),
            $"customer {_story.Ivan} has no wallet");

        await _api.WaitForEmailAsync(
            _story.Ivan, message => message.Subject == "We could not verify your identity", "KYC rejected");
    }

    // Case 3: a top-up is accepted (202 Pending), the card gateway in Partners answers through Kafka, and Wallet.Worker
    // credits it once; the Idempotency-Key makes a retry of the request safe.
    [StorylineFact]
    public async Task A_top_up_is_credited_once_however_often_it_is_sent()
    {
        var walletId = _story.AliceWalletId;
        var before = await _api.GetWalletAsync(walletId);
        const long amount = 10_000_000;
        var key = Guid.NewGuid().ToString();
        var path = $"api/wallets/{walletId}/top-ups";

        using var first = await _api.PostWithKeyAsync(path, new { amount }, key);
        await StorylineApi.ExpectStatusAsync(first, HttpStatusCode.Accepted, "top-up");
        var accepted = await StorylineApi.ReadAsync<TopUpAcceptedDto>(first);
        Assert.Equal("Pending", accepted.Status);

        var topUp = await _api.WaitForTopUpAsync(accepted.TopUpId);
        Assert.Equal("Completed", topUp.Status);
        Assert.Equal(amount, topUp.Amount);

        using var replay = await _api.PostWithKeyAsync(path, new { amount }, key);
        await StorylineApi.ExpectStatusAsync(replay, HttpStatusCode.Accepted, "replayed top-up");
        Assert.True(replay.Headers.TryGetValues("Idempotency-Replayed", out var replayed) && replayed.Single() == "true",
            "A replay carries Idempotency-Replayed: true.");
        Assert.Equal(accepted.TopUpId, (await StorylineApi.ReadAsync<TopUpAcceptedDto>(replay)).TopUpId);

        using var reused = await _api.PostWithKeyAsync(path, new { amount = 5 }, key);
        await StorylineApi.ExpectStatusAsync(reused, HttpStatusCode.UnprocessableEntity, "same key, other body");

        var after = await _api.GetWalletAsync(walletId);
        Assert.Equal(before.Balance + amount, after.Balance);
        Assert.Equal(before.AvailableBalance + amount, after.AvailableBalance);

        await _api.WaitForEmailAboutAsync(_story.Alice, topUp.TopUpId, "You added");
    }

    // Case 4: the sender's funds are held, Screening clears the transfer, both wallets are posted.
    [StorylineFact]
    public async Task A_transfer_cleared_by_screening_moves_the_money()
    {
        await _api.TopUpAsync(_story.AliceWalletId, 1_000_000);
        var aliceBefore = await _api.GetWalletAsync(_story.AliceWalletId);
        var bobBefore = await _api.GetWalletAsync(_story.BobWalletId);
        const long amount = 250_000;

        var transferId = await _api.StartTransferAsync(_story.AliceWalletId, _story.BobWalletId, amount);
        var transfer = await _api.WaitForTransferAsync(transferId);

        Assert.Equal("Completed", transfer.Status);
        var aliceAfter = await _api.GetWalletAsync(_story.AliceWalletId);
        var bobAfter = await _api.GetWalletAsync(_story.BobWalletId);
        Assert.Equal(aliceBefore.Balance - amount, aliceAfter.Balance);
        Assert.Equal(aliceAfter.Balance, aliceAfter.AvailableBalance);
        Assert.Equal(bobBefore.Balance + amount, bobAfter.Balance);

        var screening = await _api.WaitForScreeningAsync(
            $"transferId={transferId}", check => check.TransferId == transferId, $"the screening check of transfer {transferId}");
        Assert.Equal("Cleared", screening.Status);

        await _api.WaitForEmailAboutAsync(_story.Alice, transferId, "You sent");
        await _api.WaitForEmailAboutAsync(_story.Bob, transferId, "You received");
    }

    // Case 4 across shards (S2, docs/design/11-postgres-sharding-plan.md): Rahim's and Dana's wallets live on different
    // physical shards (with the overlay "shard", databases "wallet" and "wallet_02"). A cleared transfer settles in two
    // local transactions: the sender's shard debits into its clearing account, wallet.transfer-legs carries the credit
    // to the recipient's shard, and the answer completes the transfer. Each shard's standby replays on its own, so what
    // the other shard did is awaited, not read once.
    [StorylineFact]
    public async Task A_transfer_between_wallets_on_different_shards_moves_the_money_both_ways()
    {
        var alice = _story.AliceWalletId;
        var dana = _story.DanaWalletId;
        Assert.NotEqual(ShardPlacement.PhysicalShardOf(_story.Alice), ShardPlacement.PhysicalShardOf(_story.Dana));
        Assert.Equal(ShardPlacement.VirtualShardOf(_story.Alice), ShardPlacement.VirtualShardInId(alice));
        Assert.Equal(ShardPlacement.VirtualShardOf(_story.Dana), ShardPlacement.VirtualShardInId(dana));

        await _api.TopUpAsync(alice, 500_000);
        var aliceBefore = await _api.GetWalletAsync(alice);
        var danaBefore = await _api.GetWalletAsync(dana);
        const long amount = 120_000;
        const long back = 20_000;

        var there = await _api.StartTransferAsync(alice, dana, amount);
        Assert.Equal("Completed", (await _api.WaitForTransferAsync(there)).Status);
        await _api.WaitForWalletStateAsync(dana, wallet => wallet.Balance == danaBefore.Balance + amount, $"Dana's wallet credited {amount}");
        var aliceAfter = await _api.GetWalletAsync(alice);
        Assert.Equal(aliceBefore.Balance - amount, aliceAfter.Balance);
        Assert.Equal(aliceAfter.Balance, aliceAfter.AvailableBalance);

        var returned = await _api.StartTransferAsync(dana, alice, back);
        Assert.Equal("Completed", (await _api.WaitForTransferAsync(returned)).Status);
        await _api.WaitForWalletStateAsync(alice, wallet => wallet.Balance == aliceAfter.Balance + back, $"Rahim's wallet credited {back}");
        var danaAfter = await _api.GetWalletAsync(dana);
        Assert.Equal(danaBefore.Balance + amount - back, danaAfter.Balance);
        Assert.Equal(danaAfter.Balance, danaAfter.AvailableBalance);

        // Each wallet's history is read on its own shard: the transfers it sent, and the receipts of those it received.
        var ofDana = await _api.GetTransfersOfAsync(dana);
        var ofAlice = await _api.GetTransfersOfAsync(alice);
        Assert.Contains(ofDana, t => t.TransferId == there && t.FromWalletId == alice && t.Amount == amount && t.Status == "Completed");
        Assert.Contains(ofDana, t => t.TransferId == returned && t.ToWalletId == alice && t.Status == "Completed");
        Assert.Contains(ofAlice, t => t.TransferId == there && t.ToWalletId == dana && t.Status == "Completed");
        Assert.Contains(ofAlice, t => t.TransferId == returned && t.FromWalletId == dana && t.Amount == back && t.Status == "Completed");

        // Double entry on each shard: each wallet's ledger sums to its balance, and each transfer has one leg per wallet.
        foreach (var (walletId, legOfThere, legOfReturned) in new[] { (alice, -amount, back), (dana, amount, -back) })
        {
            var ledger = await _api.GetLedgerAsync(walletId);
            Assert.Equal((await _api.GetWalletAsync(walletId)).Balance, ledger.Sum(entry => entry.Amount));
            Assert.Equal(legOfThere, Assert.Single(ledger, entry => entry.PostingId == there).Amount);
            Assert.Equal(legOfReturned, Assert.Single(ledger, entry => entry.PostingId == returned).Amount);
        }

        await _api.WaitForEmailAboutAsync(_story.Dana, there, "You received");
        await _api.WaitForEmailAboutAsync(_story.Alice, returned, "You received");
    }

    // Case 5: Screening flags a transfer over 50,000 BDT; the saga compensates by releasing the hold.
    [StorylineFact]
    public async Task A_transfer_over_the_limit_is_rejected_and_the_hold_released()
    {
        const long amount = TransferLimit + 1;
        await _api.TopUpAsync(_story.AliceWalletId, amount);
        var aliceBefore = await _api.GetWalletAsync(_story.AliceWalletId);
        var bobBefore = await _api.GetWalletAsync(_story.BobWalletId);

        var transferId = await _api.StartTransferAsync(_story.AliceWalletId, _story.BobWalletId, amount);

        // While the transfer is still being screened, the money is held: not available, but still in the balance.
        var held = await _api.GetWalletAsync(_story.AliceWalletId);
        if ((await _api.GetTransferAsync(transferId)).Status == "Screening")
        {
            Assert.Equal(aliceBefore.Balance, held.Balance);
            Assert.Equal(aliceBefore.AvailableBalance - amount, held.AvailableBalance);
        }

        var transfer = await _api.WaitForTransferAsync(transferId);
        Assert.Equal("Rejected", transfer.Status);
        Assert.Equal("amount-over-limit", transfer.RejectionReason);

        var aliceAfter = await _api.GetWalletAsync(_story.AliceWalletId);
        Assert.Equal(aliceBefore.Balance, aliceAfter.Balance);
        Assert.Equal(aliceBefore.AvailableBalance, aliceAfter.AvailableBalance);
        Assert.Equal(bobBefore.Balance, (await _api.GetWalletAsync(_story.BobWalletId)).Balance);

        var screening = await _api.WaitForScreeningAsync(
            $"transferId={transferId}", check => check.TransferId == transferId, $"the screening check of transfer {transferId}");
        Assert.Equal("Flagged", screening.Status);
        Assert.Equal("amount-over-limit", screening.ReasonCode);

        await _api.WaitForEmailAboutAsync(_story.Alice, transferId, "was not sent");
    }

    // Case 6: funds held → Payout pays through the fake bank (OK- pays, FAIL- is declined, FLAKY- fails twice and then
    // pays after retries with backoff) → the hold is captured, or released as compensation.
    [StorylineFact]
    public async Task Withdrawals_are_paid_out_or_compensated()
    {
        const long amount = 100_000;
        await _api.TopUpAsync(_story.AliceWalletId, 3 * amount);
        var before = await _api.GetWalletAsync(_story.AliceWalletId);

        var cases = new[]
        {
            (Ref: $"OK-{_story.Run}", Withdrawal: "Completed", Payout: "Succeeded"),
            (Ref: $"FAIL-{_story.Run}", Withdrawal: "Failed", Payout: "Failed"),
            (Ref: $"FLAKY-{_story.Run}", Withdrawal: "Completed", Payout: "Succeeded"),
        };
        var started = new List<(string Ref, string Withdrawal, string Payout, Guid Id)>();
        foreach (var c in cases)
        {
            started.Add((c.Ref, c.Withdrawal, c.Payout, await _api.StartWithdrawalAsync(_story.AliceWalletId, amount, c.Ref)));
        }

        foreach (var (reference, expectedWithdrawal, expectedPayout, id) in started)
        {
            var withdrawal = await _api.WaitForWithdrawalAsync(id);
            Assert.True(expectedWithdrawal == withdrawal.Status, $"{reference}: expected {expectedWithdrawal}, got {withdrawal}");

            var payout = await _api.GetPayoutAsync(id);
            Assert.True(expectedPayout == payout.Status, $"{reference}: expected payout {expectedPayout}, got {payout}");
            Assert.Equal(amount, payout.Amount);
            Assert.Equal(_story.AliceWalletId, payout.WalletId);
            Assert.NotEqual(reference, payout.BeneficiaryRef); // masked: only the last four characters show
            Assert.EndsWith(reference[^4..], payout.BeneficiaryRef, StringComparison.Ordinal);

            if (reference.StartsWith("FLAKY-", StringComparison.Ordinal))
            {
                Assert.True(payout.Attempts >= 3, $"FLAKY- succeeds on the third attempt; got {payout}");
            }

            if (expectedWithdrawal == "Failed")
            {
                Assert.False(string.IsNullOrEmpty(withdrawal.FailureReason), $"A failed withdrawal says why: {withdrawal}");
                await _api.WaitForEmailAboutAsync(_story.Alice, id, "failed");
            }
            else
            {
                await _api.WaitForEmailAboutAsync(_story.Alice, id, "was paid out");
            }
        }

        // Two paid out, one released: nothing is left on hold.
        var after = await _api.GetWalletAsync(_story.AliceWalletId);
        Assert.Equal(before.Balance - (2 * amount), after.Balance);
        Assert.Equal(after.Balance, after.AvailableBalance);
    }

    // Business rule: not enough available money → 409, and nothing is held or stored.
    [StorylineFact]
    public async Task Moving_more_than_the_available_balance_is_a_conflict()
    {
        var before = await _api.GetWalletAsync(_story.BobWalletId);
        var tooMuch = before.AvailableBalance + 1;

        using var transfer = await _api.PostWithKeyAsync(
            "api/transfers", new { fromWalletId = _story.BobWalletId, toWalletId = _story.AliceWalletId, amount = tooMuch });
        await StorylineApi.ExpectStatusAsync(transfer, HttpStatusCode.Conflict, "transfer more than the balance");

        using var withdrawal = await _api.PostWithKeyAsync(
            "api/withdrawals", new { walletId = _story.BobWalletId, amount = tooMuch, bankAccountRef = $"OK-{_story.Run}" });
        await StorylineApi.ExpectStatusAsync(withdrawal, HttpStatusCode.Conflict, "withdraw more than the balance");

        var after = await _api.GetWalletAsync(_story.BobWalletId);
        Assert.Equal(before.Balance, after.Balance);
        Assert.Equal(before.AvailableBalance, after.AvailableBalance);
    }

    // Double-entry: a wallet's ledger entries (signed) add up to its balance, and a transfer's two legs cancel out.
    [StorylineFact]
    public async Task Every_wallets_ledger_sums_to_its_balance()
    {
        // Some activity of its own, so the check never runs on empty ledgers whatever the test order.
        const long amount = 10_000;
        await _api.TopUpAsync(_story.AliceWalletId, amount);
        var transferId = await _api.StartTransferAsync(_story.AliceWalletId, _story.BobWalletId, amount);
        Assert.Equal("Completed", (await _api.WaitForTransferAsync(transferId)).Status);

        var legs = new List<LedgerEntryDto>();
        foreach (var walletId in new[] { _story.AliceWalletId, _story.BobWalletId })
        {
            var ledger = await _api.GetLedgerAsync(walletId);
            var wallet = await _api.GetWalletAsync(walletId);

            Assert.All(ledger, entry => Assert.NotEqual(0, entry.Amount));
            Assert.Equal(wallet.Balance, ledger.Sum(entry => entry.Amount));
            legs.AddRange(ledger.Where(entry => entry.PostingId == transferId));
        }

        Assert.Equal([-amount, amount], legs.Select(entry => entry.Amount).Order());
        Assert.All(legs, entry => Assert.Equal("Transfer", entry.Kind));
    }

    [StorylineFact]
    public async Task Accounting_posts_balanced_entries_for_a_top_up_and_a_transfer()
    {
        const long amount = 7_000;
        var topUp = await _api.TopUpAsync(_story.AliceWalletId, amount);
        var transferId = await _api.StartTransferAsync(_story.AliceWalletId, _story.BobWalletId, amount);
        Assert.Equal("Completed", (await _api.WaitForTransferAsync(transferId)).Status);

        var topUpEntries = await _api.WaitForJournalEntriesAsync(topUp.TopUpId, "top-up");
        var transferEntries = await _api.WaitForJournalEntriesAsync(transferId, "transfer-hold", "transfer-completed");

        var topUpEntry = Assert.Single(topUpEntries);
        Assert.Equal(amount, topUpEntry.Amount);
        Assert.Contains(topUpEntry.Lines, line => line.AccountCode == "customer-wallets" && line.Side == "Credit"
                                                  && line.WalletId == _story.AliceWalletId);
        Assert.Equal(2, transferEntries.Count);
        Assert.Contains(transferEntries.Single(entry => entry.Kind == "transfer-completed").Lines,
            line => line.AccountCode == "customer-wallets" && line.Side == "Credit" && line.WalletId == _story.BobWalletId);
        Assert.All(topUpEntries.Concat(transferEntries), entry =>
            Assert.Equal(
                entry.Lines.Where(line => line.Side == "Debit").Sum(line => line.Amount),
                entry.Lines.Where(line => line.Side == "Credit").Sum(line => line.Amount)));

        Assert.True((await _api.GetTrialBalanceAsync()).Balanced, "trial balance");

        // Alice's sub-ledger matches the balance Wallet reported after her latest top-up (once Accounting has caught
        // up with every event of hers that took effect before it).
        var reconciliation = await StorylineApi.EventuallyAsync(
            async () =>
            {
                var report = await _api.GetReconciliationAsync();
                return report.Wallets.Mismatches.Any(mismatch => mismatch.WalletId == _story.AliceWalletId) ? null : report;
            },
            StorylineApi.SagaPatience,
            "no reconciliation mismatch for Alice's wallet");
        Assert.True(reconciliation.TrialBalance.Balanced);
    }
}
