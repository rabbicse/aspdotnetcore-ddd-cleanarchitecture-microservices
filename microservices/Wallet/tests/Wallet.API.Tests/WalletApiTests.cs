using System.Net;
using System.Net.Http.Json;
using Mehedi.EventBus.Outbox;
using Mehedi.Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wallet.Application.UseCases.TopUps.Commands;
using Wallet.Application.UseCases.Transfers.Commands;
using Wallet.Application.UseCases.Wallets.Commands;
using Wallet.Application.UseCases.Withdrawals.Commands;
using Wallet.Infrastructure.Persistence;

namespace Wallet.API.Tests;

/// <summary>
/// The HTTP contract the web and mobile clients build against (microservices/Wallet/docs/api.md), on SQLite in memory.
/// Wallets are opened the way Wallet.Worker opens them (the open-wallet command), since no endpoint opens one.
/// </summary>
public class WalletApiTests(WalletAPIFactory factory) : IClassFixture<WalletAPIFactory>
{
    // ---- wallets --------------------------------------------------------------------------------

    [Fact]
    public async Task A_wallet_is_found_by_id_and_by_customer()
    {
        var customerId = Guid.NewGuid();
        var walletId = await OpenWalletAsync(customerId);
        using var client = factory.CreateClient();

        var byId = await client.GetFromJsonAsync<WalletBody>($"/api/wallets/{walletId}");
        var byCustomer = await client.GetFromJsonAsync<WalletBody>($"/api/wallets?customerId={customerId}");

        Assert.NotNull(byId);
        Assert.Equal(byId, byCustomer);
        Assert.Equal(walletId, byId.WalletId);
        Assert.Equal(customerId, byId.CustomerId);
        Assert.Equal(0, byId.Balance);
        Assert.Equal(0, byId.AvailableBalance);
        Assert.Equal("BDT", byId.Currency);
        Assert.Equal(0, byId.Version);
    }

    [Fact]
    public async Task An_unknown_wallet_is_404_with_problem_details()
    {
        using var client = factory.CreateClient();

        using var byId = await client.GetAsync(new Uri($"/api/wallets/{Guid.NewGuid()}", UriKind.Relative));
        using var byCustomer = await client.GetAsync(new Uri($"/api/wallets?customerId={Guid.NewGuid()}", UriKind.Relative));
        using var ledger = await client.GetAsync(new Uri($"/api/wallets/{Guid.NewGuid()}/ledger", UriKind.Relative));

        Assert.All([byId, byCustomer, ledger], response =>
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        });
    }

    [Fact]
    public async Task With_auth_off_there_is_no_my_wallet_and_every_wallet_is_whole()
    {
        var customerId = Guid.NewGuid();
        await SendAsync(new OpenWalletCommand(customerId, DateTime.UtcNow, "someone"));
        using var client = factory.CreateClient();

        using var me = await client.GetAsync(new Uri("/api/wallets/me", UriKind.Relative));
        var byCustomer = await client.GetFromJsonAsync<System.Text.Json.JsonElement>($"/api/wallets?customerId={customerId}");

        Assert.Equal(HttpStatusCode.NotFound, me.StatusCode);
        Assert.True(byCustomer.TryGetProperty("balance", out _));
        Assert.True(byCustomer.TryGetProperty("version", out _));
    }

    [Fact]
    public async Task Looking_up_a_wallet_needs_a_customer_id()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/api/wallets", UriKind.Relative));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ---- top-ups --------------------------------------------------------------------------------

    [Fact]
    public async Task A_top_up_is_accepted_pending_and_credits_the_wallet_once_the_card_is_charged()
    {
        var walletId = await OpenWalletAsync();
        using var client = factory.CreateClient();

        using var response = await TopUpAsync(client, walletId, 5_000, "top-up-1");

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.False(response.Headers.Contains("Idempotency-Replayed"));
        var accepted = await response.Content.ReadFromJsonAsync<AcceptedTopUp>();
        Assert.NotNull(accepted);
        Assert.Equal("Pending", accepted.Status);
        Assert.Equal($"/api/top-ups/{accepted.TopUpId}", response.Headers.Location?.OriginalString);

        // Nothing is credited before the card gateway answers; the charge request waits in the outbox.
        var pending = await client.GetFromJsonAsync<TopUpBody>($"/api/top-ups/{accepted.TopUpId}");
        Assert.Equal(new TopUpBody(accepted.TopUpId, walletId, 5_000, "BDT", "Pending", null, pending!.CreatedOn, pending.UpdatedOn), pending);
        Assert.Equal(0, (await client.GetFromJsonAsync<WalletBody>($"/api/wallets/{walletId}"))!.Balance);
        Assert.Empty((await client.GetFromJsonAsync<LedgerLine[]>($"/api/wallets/{walletId}/ledger"))!);
        var charge = Assert.Single(await OutboxAsync(), m => m.EventName == "wallet.card-charge-requested.v1" && m.Key == accepted.TopUpId.ToString());
        Assert.Equal("partners.card-charge-requests", charge.Topic);

        await factory.ApproveTopUpAsync(accepted.TopUpId, 5_000); // what Wallet.Worker does on partners.card-charge-approved.v1

        var completed = await client.GetFromJsonAsync<TopUpBody>($"/api/top-ups/{accepted.TopUpId}");
        Assert.Equal("Completed", completed!.Status);
        var wallet = await client.GetFromJsonAsync<WalletBody>($"/api/wallets/{walletId}");
        Assert.Equal(5_000, wallet!.Balance);
        Assert.Equal(1, wallet.Version);
        var line = Assert.Single((await client.GetFromJsonAsync<LedgerLine[]>($"/api/wallets/{walletId}/ledger?limit=50"))!);
        Assert.Equal(accepted.TopUpId, line.PostingId);
        Assert.Equal("TopUp", line.Kind);
        Assert.Equal(5_000, line.Amount);
        Assert.Contains(await OutboxAsync(), m => m.EventName == "wallet.topped-up.v1" && m.Key == walletId.ToString());
    }

    [Fact]
    public async Task A_declined_card_leaves_the_balance_and_shows_the_reason()
    {
        var walletId = await OpenWalletAsync();
        using var client = factory.CreateClient();
        using var response = await TopUpAsync(client, walletId, 5_000, "declined");
        var accepted = await response.Content.ReadFromJsonAsync<AcceptedTopUp>();

        await SendAsync(new DeclineTopUpCommand(accepted!.TopUpId, "card-declined")); // on partners.card-charge-declined.v1

        var declined = await client.GetFromJsonAsync<TopUpBody>($"/api/top-ups/{accepted.TopUpId}");
        Assert.Equal("Declined", declined!.Status);
        Assert.Equal("card-declined", declined.DeclineReason);
        Assert.Equal(0, (await client.GetFromJsonAsync<WalletBody>($"/api/wallets/{walletId}"))!.Balance);
        Assert.Contains(await OutboxAsync(), m => m.EventName == "wallet.top-up-declined.v1" && m.Key == walletId.ToString());
    }

    [Fact]
    public async Task An_unknown_top_up_is_404()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri($"/api/top-ups/{Guid.NewGuid()}", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task The_same_key_and_body_replay_the_first_response_and_change_nothing()
    {
        var walletId = await OpenWalletAsync();
        using var client = factory.CreateClient();

        using var first = await TopUpAsync(client, walletId, 5_000, "same-key");
        using var second = await TopUpAsync(client, walletId, 5_000, "same-key");

        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        Assert.Equal("true", Assert.Single(second.Headers.GetValues("Idempotency-Replayed")));
        Assert.Equal(first.Headers.Location, second.Headers.Location);
        var accepted = await first.Content.ReadFromJsonAsync<AcceptedTopUp>();
        Assert.Equal(accepted, await second.Content.ReadFromJsonAsync<AcceptedTopUp>());
        Assert.Single(await OutboxAsync(), m => m.EventName == "wallet.card-charge-requested.v1" && m.Key == accepted!.TopUpId.ToString());
    }

    [Fact]
    public async Task The_same_key_with_another_body_is_422()
    {
        var walletId = await OpenWalletAsync();
        using var client = factory.CreateClient();
        using var first = await TopUpAsync(client, walletId, 5_000, "reused-key");

        using var second = await TopUpAsync(client, walletId, 6_000, "reused-key");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, second.StatusCode);
        Assert.Equal("application/problem+json", second.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task A_top_up_without_an_idempotency_key_is_400()
    {
        var walletId = await OpenWalletAsync();
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync($"/api/wallets/{walletId}/top-ups", new { amount = 5_000 });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Idempotency-Key", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(100_000_001)]
    public async Task A_top_up_amount_out_of_range_is_400(long amount)
    {
        var walletId = await OpenWalletAsync();
        using var client = factory.CreateClient();

        using var response = await TopUpAsync(client, walletId, amount, Guid.NewGuid().ToString());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task A_top_up_of_an_unknown_wallet_is_404()
    {
        using var client = factory.CreateClient();

        using var response = await TopUpAsync(client, Guid.NewGuid(), 5_000, "k");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ---- transfers ------------------------------------------------------------------------------

    [Fact]
    public async Task A_transfer_is_accepted_held_and_completed_when_screening_clears_it()
    {
        var sender = await OpenWalletAsync();
        var recipient = await OpenWalletAsync();
        using var client = factory.CreateClient();
        await factory.FundAsync(client, sender, 10_000, "seed");

        using var response = await TransferAsync(client, sender, recipient, 2_500, "transfer-1");

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var accepted = await response.Content.ReadFromJsonAsync<AcceptedTransfer>();
        Assert.NotNull(accepted);
        Assert.Equal("Screening", accepted.Status);
        Assert.Equal($"/api/transfers/{accepted.TransferId}", response.Headers.Location?.AbsolutePath);

        var held = await client.GetFromJsonAsync<WalletBody>($"/api/wallets/{sender}");
        Assert.Equal(10_000, held!.Balance);
        Assert.Equal(7_500, held.AvailableBalance);
        var screening = await client.GetFromJsonAsync<TransferBody>($"/api/transfers/{accepted.TransferId}");
        Assert.Equal(new TransferBody(accepted.TransferId, sender, recipient, 2_500, "BDT", "Screening", null, screening!.CreatedOn, screening.UpdatedOn), screening);
        Assert.Contains(await OutboxAsync(), m => m.Topic == "screening.requests" && m.Key == accepted.TransferId.ToString());

        await SendAsync(new CompleteTransferCommand(accepted.TransferId)); // what Wallet.Worker does on screening.transfer-cleared.v1

        var completed = await client.GetFromJsonAsync<TransferBody>($"/api/transfers/{accepted.TransferId}");
        Assert.Equal("Completed", completed!.Status);
        Assert.Equal(7_500, (await client.GetFromJsonAsync<WalletBody>($"/api/wallets/{sender}"))!.Balance);
        Assert.Equal(2_500, (await client.GetFromJsonAsync<WalletBody>($"/api/wallets/{recipient}"))!.Balance);
        var senderLedger = await client.GetFromJsonAsync<LedgerLine[]>($"/api/wallets/{sender}/ledger");
        Assert.Equal(-2_500, senderLedger![0].Amount); // newest first
        Assert.Equal("Transfer", senderLedger[0].Kind);
    }

    [Fact]
    public async Task A_flagged_transfer_is_rejected_with_the_reason_and_the_money_is_free_again()
    {
        var sender = await OpenWalletAsync();
        var recipient = await OpenWalletAsync();
        using var client = factory.CreateClient();
        await factory.FundAsync(client, sender, 10_000, "seed");
        using var response = await TransferAsync(client, sender, recipient, 2_500, "transfer-1");
        var accepted = await response.Content.ReadFromJsonAsync<AcceptedTransfer>();

        await SendAsync(new RejectTransferCommand(accepted!.TransferId, "amount-over-limit"));

        var rejected = await client.GetFromJsonAsync<TransferBody>($"/api/transfers/{accepted.TransferId}");
        Assert.Equal("Rejected", rejected!.Status);
        Assert.Equal("amount-over-limit", rejected.RejectionReason);
        var wallet = await client.GetFromJsonAsync<WalletBody>($"/api/wallets/{sender}");
        Assert.Equal(10_000, wallet!.AvailableBalance);
    }

    [Fact]
    public async Task A_transfer_without_enough_money_is_409_and_stores_nothing()
    {
        var sender = await OpenWalletAsync();
        var recipient = await OpenWalletAsync();
        using var client = factory.CreateClient();
        await factory.FundAsync(client, sender, 1_000, "seed");

        using var response = await TransferAsync(client, sender, recipient, 2_500, "too-much");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var wallet = await client.GetFromJsonAsync<WalletBody>($"/api/wallets/{sender}");
        Assert.Equal(1_000, wallet!.AvailableBalance);
        Assert.Equal(1, wallet.Version);

        // Nothing was stored for the key either: after a top-up the same key works.
        await factory.FundAsync(client, sender, 5_000, "seed-2");
        using var retry = await TransferAsync(client, sender, recipient, 2_500, "too-much");
        Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
    }

    [Fact]
    public async Task A_repeated_transfer_request_is_replayed()
    {
        var sender = await OpenWalletAsync();
        var recipient = await OpenWalletAsync();
        using var client = factory.CreateClient();
        await factory.FundAsync(client, sender, 10_000, "seed");

        using var first = await TransferAsync(client, sender, recipient, 2_500, "transfer-1");
        using var second = await TransferAsync(client, sender, recipient, 2_500, "transfer-1");
        using var different = await TransferAsync(client, sender, recipient, 2_600, "transfer-1");

        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        Assert.Equal("true", Assert.Single(second.Headers.GetValues("Idempotency-Replayed")));
        Assert.Equal(first.Headers.Location, second.Headers.Location);
        Assert.Equal(await first.Content.ReadFromJsonAsync<AcceptedTransfer>(), await second.Content.ReadFromJsonAsync<AcceptedTransfer>());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, different.StatusCode);
        Assert.Equal(7_500, (await client.GetFromJsonAsync<WalletBody>($"/api/wallets/{sender}"))!.AvailableBalance);
    }

    [Fact]
    public async Task A_transfer_to_an_unknown_wallet_is_404_and_to_the_same_wallet_400()
    {
        var sender = await OpenWalletAsync();
        using var client = factory.CreateClient();
        await factory.FundAsync(client, sender, 10_000, "seed");

        using var unknown = await TransferAsync(client, sender, Guid.NewGuid(), 100, "a");
        using var same = await TransferAsync(client, sender, sender, 100, "b");
        using var zero = await TransferAsync(client, sender, Guid.NewGuid(), 0, "c");
        using var noKey = await client.PostAsJsonAsync("/api/transfers", new { fromWalletId = sender, toWalletId = Guid.NewGuid(), amount = 1 });

        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, same.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, zero.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, noKey.StatusCode);
    }

    [Fact]
    public async Task An_unknown_transfer_is_404()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri($"/api/transfers/{Guid.NewGuid()}", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ---- withdrawals ----------------------------------------------------------------------------

    [Fact]
    public async Task A_withdrawal_is_accepted_held_and_completed_when_the_payout_succeeds()
    {
        var walletId = await OpenWalletAsync();
        using var client = factory.CreateClient();
        await factory.FundAsync(client, walletId, 10_000, "seed");

        using var response = await WithdrawAsync(client, walletId, 4_000, "bank-ref-1", "withdraw-1");

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var accepted = await response.Content.ReadFromJsonAsync<AcceptedWithdrawal>();
        Assert.Equal("PayoutPending", accepted!.Status);
        Assert.Equal($"/api/withdrawals/{accepted.WithdrawalId}", response.Headers.Location?.AbsolutePath);
        Assert.Equal(6_000, (await client.GetFromJsonAsync<WalletBody>($"/api/wallets/{walletId}"))!.AvailableBalance);
        Assert.Contains(await OutboxAsync(), m => m.Topic == "payout.requests" && m.Key == accepted.WithdrawalId.ToString());

        await SendAsync(new CompleteWithdrawalCommand(accepted.WithdrawalId)); // on payout.succeeded.v1

        var completed = await client.GetFromJsonAsync<WithdrawalBody>($"/api/withdrawals/{accepted.WithdrawalId}");
        Assert.Equal(new WithdrawalBody(accepted.WithdrawalId, walletId, 4_000, "BDT", "Completed", null, completed!.CreatedOn, completed.UpdatedOn), completed);
        Assert.Equal(6_000, (await client.GetFromJsonAsync<WalletBody>($"/api/wallets/{walletId}"))!.Balance);
    }

    [Fact]
    public async Task A_failed_payout_releases_the_hold()
    {
        var walletId = await OpenWalletAsync();
        using var client = factory.CreateClient();
        await factory.FundAsync(client, walletId, 10_000, "seed");
        using var response = await WithdrawAsync(client, walletId, 4_000, "bank-ref-1", "withdraw-1");
        var accepted = await response.Content.ReadFromJsonAsync<AcceptedWithdrawal>();

        await SendAsync(new FailWithdrawalCommand(accepted!.WithdrawalId, "attempts-exhausted"));

        var failed = await client.GetFromJsonAsync<WithdrawalBody>($"/api/withdrawals/{accepted.WithdrawalId}");
        Assert.Equal("Failed", failed!.Status);
        Assert.Equal("attempts-exhausted", failed.FailureReason);
        var wallet = await client.GetFromJsonAsync<WalletBody>($"/api/wallets/{walletId}");
        Assert.Equal(10_000, wallet!.Balance);
        Assert.Equal(10_000, wallet.AvailableBalance);
    }

    [Fact]
    public async Task Withdrawal_errors_follow_the_contract()
    {
        var walletId = await OpenWalletAsync();
        using var client = factory.CreateClient();
        await factory.FundAsync(client, walletId, 1_000, "seed");

        using var tooMuch = await WithdrawAsync(client, walletId, 4_000, "bank-ref-1", "a");
        using var unknown = await WithdrawAsync(client, Guid.NewGuid(), 100, "bank-ref-1", "b");
        using var noRef = await WithdrawAsync(client, walletId, 100, "", "c");
        using var unknownWithdrawal = await client.GetAsync(new Uri($"/api/withdrawals/{Guid.NewGuid()}", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Conflict, tooMuch.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, noRef.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknownWithdrawal.StatusCode);
    }

    // ---- helpers --------------------------------------------------------------------------------

    private async Task<Guid> OpenWalletAsync(Guid? customerId = null)
    {
        var result = await SendAsync(new OpenWalletCommand(customerId ?? Guid.NewGuid(), DateTime.UtcNow));
        return result.Value;
    }

    private async Task<TResponse> SendAsync<TResponse>(IRequest<TResponse> request)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMediator>().Send(request);
    }

    private async Task<List<OutboxMessage>> OutboxAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<WalletDbContext>().Set<OutboxMessage>().ToListAsync();
    }

    private static Task<HttpResponseMessage> TopUpAsync(HttpClient client, Guid walletId, long amount, string key) =>
        PostAsync(client, $"/api/wallets/{walletId}/top-ups", new { amount }, key);

    private static Task<HttpResponseMessage> TransferAsync(HttpClient client, Guid from, Guid to, long amount, string key) =>
        PostAsync(client, "/api/transfers", new { fromWalletId = from, toWalletId = to, amount }, key);

    private static Task<HttpResponseMessage> WithdrawAsync(HttpClient client, Guid walletId, long amount, string bankAccountRef, string key) =>
        PostAsync(client, "/api/withdrawals", new { walletId, amount, bankAccountRef }, key);

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, object body, string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative))
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request);
    }

    private sealed record WalletBody(
        Guid WalletId, Guid CustomerId, long Balance, long AvailableBalance, string Currency, int Version, DateTime OpenedOn);

    private sealed record AcceptedTopUp(Guid TopUpId, string Status);

    private sealed record TopUpBody(
        Guid TopUpId, Guid WalletId, long Amount, string Currency, string Status, string? DeclineReason, DateTime CreatedOn, DateTime UpdatedOn);

    private sealed record LedgerLine(Guid EntryId, Guid PostingId, string Kind, long Amount, DateTime CreatedOn);

    private sealed record AcceptedTransfer(Guid TransferId, string Status);

    private sealed record TransferBody(
        Guid TransferId, Guid FromWalletId, Guid ToWalletId, long Amount, string Currency, string Status,
        string? RejectionReason, DateTime CreatedOn, DateTime UpdatedOn);

    private sealed record AcceptedWithdrawal(Guid WithdrawalId, string Status);

    private sealed record WithdrawalBody(
        Guid WithdrawalId, Guid WalletId, long Amount, string Currency, string Status, string? FailureReason,
        DateTime CreatedOn, DateTime UpdatedOn);
}
