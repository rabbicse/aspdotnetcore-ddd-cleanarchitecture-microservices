using Mehedi.Application.SharedKernel.Enums;
using Mehedi.EventBus;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Wallet.Application.IntegrationEvents.Consumed;
using Wallet.Application.Sagas;
using Wallet.Application.UseCases.TopUps.Commands;
using Wallet.Application.UseCases.Transfers.Commands;
using Wallet.Application.UseCases.Transfers.Queries;
using Wallet.Application.UseCases.Wallets.Commands;
using Wallet.Domain.Ledger;
using Wallet.Domain.Transfers;
using Wallet.Domain.Wallets;
using Wallet.Infrastructure.Monitoring;
using Wallet.Infrastructure.Sagas;
using Wallet.Infrastructure.Sharding;
using static Wallet.Infrastructure.IntegrationTests.ShardedPostgresFixture;

namespace Wallet.Infrastructure.IntegrationTests;

/// <summary>
/// S1 on two real physical shards (docs/design/11-postgres-sharding-plan.md, section 4): the sender's wallet on
/// <c>wallet_01</c>, the recipient's on <c>wallet_02</c>. Each leg is a local transaction on one database; the
/// <c>wallet.transfer-legs</c> messages are taken from the shard's outbox and delivered to the dispatcher as Kafka
/// would, so they route by their key and pass the inbox of the shard that handles them.
/// </summary>
[Trait("Category", "Integration")]
public sealed class CrossShardTransferTests(ShardedPostgresFixture db) : IClassFixture<ShardedPostgresFixture>
{
    [Fact]
    public async Task A_transfer_across_shards_settles_in_two_local_transactions()
    {
        var (sender, recipient, transferId) = await RequestAcrossShardsAsync(2_500);

        Assert.Equal(ResultStatus.Ok, (await db.SendAsync(new CompleteTransferCommand(transferId))).Status);
        Assert.Equal("Settling", await StatusAsync(transferId));
        Assert.Equal(2_500L, await ClearingAsync(ShardOne, transferId));
        Assert.Equal(7_500L, await BalanceAsync(ShardOne, sender));

        await DeliverAsync(ShardOne, transferId, "wallet.transfer-credit-requested.v1");
        Assert.Equal(2_500L, await BalanceAsync(ShardTwo, recipient));
        Assert.Equal(-2_500L, await ClearingAsync(ShardTwo, transferId));
        Assert.Equal("Credited", await db.ScalarAsync<string>(ShardTwo, "SELECT status FROM transfer_receipts WHERE transfer_id = @id", ("id", transferId)));
        Assert.Equal(0L, await db.ScalarAsync<long>(ShardOne, "SELECT count(*) FROM transfer_receipts WHERE transfer_id = @id", ("id", transferId)));

        await DeliverAsync(ShardTwo, transferId, "wallet.transfer-credited.v1");
        Assert.Equal("Completed", await StatusAsync(transferId));
        Assert.Equal(1L, await db.ScalarAsync<long>(ShardOne,
            "SELECT count(*) FROM outbox_messages WHERE \"EventName\" = 'wallet.transfer-completed.v1' AND \"Payload\" LIKE @p", ("p", $"%{transferId}%")));

        // Every leg balanced on its own shard; the clearing accounts together net to zero.
        foreach (var shard in new[] { ShardOne, ShardTwo })
        {
            Assert.Equal(0L, await db.ScalarAsync<decimal>(shard, "SELECT coalesce(sum(amount_minor), 0) FROM ledger_entries WHERE posting_id = @id", ("id", transferId)));
        }

        await AssertReconciledAsync();

        // S2: each wallet's history is a local read on its own shard. The sender lists the transfer, the recipient its
        // receipt (the transfer row is not on the recipient's database at all).
        var ofSender = await db.SendAsync(new GetWalletTransfersQuery(sender));
        var ofRecipient = await db.SendAsync(new GetWalletTransfersQuery(recipient));
        Assert.Equal((transferId, "Completed"), (Assert.Single(ofSender.Value).TransferId, ofSender.Value[0].Status));
        var received = Assert.Single(ofRecipient.Value);
        Assert.Equal((transferId, sender, recipient, 2_500L, "Completed"),
            (received.TransferId, received.FromWalletId, received.ToWalletId, received.Amount, received.Status));
        Assert.Equal(0L, await db.ScalarAsync<long>(ShardTwo, "SELECT count(*) FROM transfers WHERE id = @id", ("id", transferId)));
    }

    [Fact]
    public async Task A_recipient_suspended_on_its_shard_refuses_the_credit_and_the_sender_is_refunded()
    {
        var (sender, recipient, transferId) = await RequestAcrossShardsAsync(1_000);
        var recipientCustomer = await db.ScalarAsync<Guid>(ShardTwo, "SELECT customer_id FROM wallets WHERE id = @id", ("id", recipient));
        Assert.Equal(ResultStatus.Ok, (await db.SendAsync(new SuspendWalletCommand(recipientCustomer, WalletAccount.KycRejectedReason))).Status);
        await db.SendAsync(new CompleteTransferCommand(transferId));

        await DeliverAsync(ShardOne, transferId, "wallet.transfer-credit-requested.v1");
        Assert.Equal("Refused", await db.ScalarAsync<string>(ShardTwo, "SELECT status FROM transfer_receipts WHERE transfer_id = @id", ("id", transferId)));
        Assert.Equal(0L, await BalanceAsync(ShardTwo, recipient));
        await DeliverAsync(ShardTwo, transferId, "wallet.transfer-credit-refused.v1");

        Assert.Equal("Rejected", await StatusAsync(transferId));
        Assert.Equal(Transfer.RecipientUnavailableReason, await db.ScalarAsync<string>(ShardOne, "SELECT rejection_reason FROM transfers WHERE id = @id", ("id", transferId)));
        Assert.Equal(10_000L, await BalanceAsync(ShardOne, sender));
        Assert.Equal(0L, await db.ScalarAsync<decimal>(ShardOne,
            "SELECT coalesce(sum(amount_minor), 0) FROM ledger_entries WHERE account = 'Clearing' AND posting_id IN (@id, @refund)",
            ("id", transferId), ("refund", Posting.RefundIdOf(transferId))));
        await AssertReconciledAsync();

        // The recipient's history shows the refusal (its receipt), the sender's the rejected transfer.
        var received = Assert.Single((await db.SendAsync(new GetWalletTransfersQuery(recipient))).Value);
        Assert.Equal(("Rejected", Transfer.RecipientUnavailableReason), (received.Status, received.RejectionReason));
    }

    [Fact]
    public async Task A_redelivered_or_repeated_credit_request_credits_once()
    {
        var (_, recipient, transferId) = await RequestAcrossShardsAsync(700);
        await db.SendAsync(new CompleteTransferCommand(transferId));
        var request = await LegAsync(ShardOne, transferId, "wallet.transfer-credit-requested.v1");

        await DispatchAsync(request);
        await DispatchAsync(request); // redelivered: skipped by the recipient shard's inbox

        // Unanswered past the re-ask delay: asked for again (a new event id), answered again, credited nothing more.
        await db.ScalarAsync<int>(ShardOne, "UPDATE transfers SET credit_requested_on = now() - interval '1 hour' WHERE id = @id RETURNING 1", ("id", transferId));
        Assert.True(await db.Services.GetRequiredService<TransferCreditResendService>().SweepAsync(CancellationToken.None) >= 1);
        var requests = await LegsAsync(ShardOne, transferId, "wallet.transfer-credit-requested.v1");
        Assert.Equal(2, requests.Count);
        await DispatchAsync(requests.Single(row => row.Id != request.Id));

        Assert.Equal(700L, await BalanceAsync(ShardTwo, recipient));
        Assert.Equal(1L, await db.ScalarAsync<long>(ShardTwo, "SELECT count(*) FROM inbox_messages WHERE \"EventId\" = @id", ("id", request.Id)));
        var answers = await LegsAsync(ShardTwo, transferId, "wallet.transfer-credited.v1");
        Assert.Equal(2, answers.Count);
        foreach (var answer in answers)
        {
            await DispatchAsync(answer);
        }

        Assert.Equal("Completed", await StatusAsync(transferId));
        Assert.Equal(1, await db.ScalarAsync<int>(ShardOne, "SELECT credit_resends FROM transfers WHERE id = @id", ("id", transferId)));
        await AssertReconciledAsync();
    }

    [Fact]
    public async Task A_transfer_stuck_settling_is_reported_on_its_shard_and_settles_when_the_answer_comes()
    {
        var (_, _, transferId) = await RequestAcrossShardsAsync(300);
        await db.SendAsync(new CompleteTransferCommand(transferId));
        await db.ScalarAsync<int>(ShardOne, "UPDATE transfers SET updated_on = now() - interval '1 hour' WHERE id = @id RETURNING 1", ("id", transferId));
        var monitor = db.Services.GetRequiredService<ClearingReconciliationMonitor>();

        var stuck = await monitor.RefreshAsync(CancellationToken.None);
        Assert.True(stuck[ShardOne].Stuck >= 1);
        Assert.True(stuck[ShardOne].OldestSettlingSince <= DateTime.UtcNow.AddMinutes(-59));
        Assert.Equal(0, stuck[ShardTwo].Settling);
        Assert.All(stuck.Values, shard => Assert.Equal(0, shard.Mismatch));

        await DeliverAsync(ShardOne, transferId, "wallet.transfer-credit-requested.v1");
        await DeliverAsync(ShardTwo, transferId, "wallet.transfer-credited.v1");

        var settled = await monitor.RefreshAsync(CancellationToken.None);
        Assert.Equal(stuck[ShardOne].Stuck - 1, settled[ShardOne].Stuck);
        Assert.All(settled.Values, shard => Assert.Equal(0, shard.Mismatch));
    }

    // On every shard the clearing balance is what its transfers and receipts say.
    private async Task AssertReconciledAsync()
    {
        var scopes = db.Services.GetRequiredService<IServiceScopeFactory>();
        foreach (var shard in db.Map.Shards)
        {
            await using var scope = scopes.CreateShardScope(shard);
            var statistics = await scope.ServiceProvider.GetRequiredService<IClearingReconciliationReader>()
                .ReadAsync(DateTime.UtcNow.AddMinutes(-10), CancellationToken.None);
            Assert.Equal(0, statistics.Mismatch);
        }
    }

    private async Task<(Guid Sender, Guid Recipient, Guid Transfer)> RequestAcrossShardsAsync(long amount)
    {
        var sender = (await db.SendAsync(new OpenWalletCommand(db.CustomerOn(ShardOne), DateTime.UtcNow))).Value;
        var recipient = (await db.SendAsync(new OpenWalletCommand(db.CustomerOn(ShardTwo), DateTime.UtcNow))).Value;
        var topUp = (await db.SendAsync(new TopUpWalletCommand(sender, 10_000, "fund"))).Value.Body!.TopUpId;
        await db.SendAsync(new CompleteTopUpCommand(topUp, 10_000, "BDT", "test-card"));

        // The recipient lives on the other shard: read there, never touched by the sender's transaction.
        var accepted = await db.SendAsync(new RequestTransferCommand(sender, recipient, amount, "send"));
        Assert.Equal(ResultStatus.Ok, accepted.Status);
        return (sender, recipient, accepted.Value.Body!.TransferId);
    }

    private Task<string?> StatusAsync(Guid transferId) =>
        db.ScalarAsync<string>(ShardOne, "SELECT status FROM transfers WHERE id = @id", ("id", transferId));

    private Task<long> BalanceAsync(string shard, Guid walletId) =>
        db.ScalarAsync<long>(shard, "SELECT balance_minor FROM wallets WHERE id = @id", ("id", walletId));

    private async Task<long> ClearingAsync(string shard, Guid transferId) => (long)await db.ScalarAsync<decimal>(shard,
        "SELECT coalesce(sum(amount_minor), 0) FROM ledger_entries WHERE account = 'Clearing' AND posting_id = @id", ("id", transferId));

    private async Task DeliverAsync(string shard, Guid transferId, string eventName) =>
        await DispatchAsync(await LegAsync(shard, transferId, eventName));

    private async Task<Leg> LegAsync(string shard, Guid transferId, string eventName) =>
        Assert.Single(await LegsAsync(shard, transferId, eventName));

    private async Task<List<Leg>> LegsAsync(string shard, Guid transferId, string eventName)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString(shard));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT \"Id\", \"Topic\", \"Key\", \"EventName\", \"Payload\" FROM outbox_messages " +
            "WHERE \"Topic\" = 'wallet.transfer-legs' AND \"EventName\" = @name AND \"Payload\" LIKE @p ORDER BY \"OccurredOnUtc\"", connection);
        command.Parameters.AddWithValue("name", eventName);
        command.Parameters.AddWithValue("p", $"%{transferId}%");
        var legs = new List<Leg>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            legs.Add(new Leg(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4)));
        }

        return legs;
    }

    // An outbox row as the shard's relay publishes it and Kafka hands it to Wallet.Worker: same topic, key, payload.
    private Task<DispatchOutcome> DispatchAsync(Leg leg) =>
        db.Services.GetRequiredService<IMessageDispatcher>().DispatchAsync(
            new IncomingMessage(leg.Topic, leg.Key, System.Text.Encoding.UTF8.GetBytes(leg.Payload),
                new Dictionary<string, string> { [EventHeaders.EventName] = leg.EventName, [EventHeaders.EventId] = leg.Id.ToString() }),
            "wallet", CancellationToken.None);

    private sealed record Leg(Guid Id, string Topic, string Key, string EventName, string Payload);
}
