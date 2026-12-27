using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Mehedi.Mediator;
using Microsoft.Extensions.DependencyInjection;
using Wallet.Application.UseCases.Transfers.Commands;
using Wallet.Application.UseCases.Wallets.Commands;

namespace Wallet.API.Tests;

/// <summary>
/// A wallet's transfer and withdrawal history (<c>GET /api/wallets/{walletId}/transfers</c> and <c>.../withdrawals</c>,
/// microservices/Wallet/docs/api.md): newest first, paged with <c>limit</c> and <c>offset</c>, on SQLite in memory.
/// </summary>
public class WalletHistoryApiTests(WalletAPIFactory factory) : IClassFixture<WalletAPIFactory>
{
    [Fact]
    public async Task Transfers_sent_and_received_are_listed_newest_first_page_by_page()
    {
        var mine = await OpenWalletAsync(factory);
        var other = await OpenWalletAsync(factory);
        using var client = factory.CreateClient();
        await factory.FundAsync(client, mine, 10_000, "seed-mine");
        await factory.FundAsync(client, other, 10_000, "seed-other");

        var first = await TransferAsync(client, mine, other, 100, "t1");     // sent
        var second = await TransferAsync(client, other, mine, 200, "t2");    // received: listed once it is credited
        var third = await TransferAsync(client, mine, other, 300, "t3");     // sent
        await SendAsync(factory, new CompleteTransferCommand(second));       // credited now, so the newest line

        var page1 = await client.GetFromJsonAsync<TransferLine[]>($"/api/wallets/{mine}/transfers?limit=2");
        var page2 = await client.GetFromJsonAsync<TransferLine[]>($"/api/wallets/{mine}/transfers?limit=2&offset=2");
        var past = await client.GetFromJsonAsync<TransferLine[]>($"/api/wallets/{mine}/transfers?limit=2&offset=4");
        var all = await client.GetFromJsonAsync<TransferLine[]>($"/api/wallets/{mine}/transfers");

        // A received transfer is listed from its receipt, at the time it reached the wallet (after the third was sent).
        Assert.Equal([second, third], page1!.Select(line => line.TransferId));
        Assert.Equal([first], page2!.Select(line => line.TransferId));
        Assert.Empty(past!);
        Assert.Equal([second, third, first], all!.Select(line => line.TransferId));

        var received = Assert.Single(all, line => line.TransferId == second);
        Assert.Equal(new TransferLine(second, other, mine, 200, "BDT", "Completed", null, received.CreatedOn, received.UpdatedOn), received);
        var sent = Assert.Single(all, line => line.TransferId == third);
        Assert.Equal((mine, other, "Screening"), (sent.FromWalletId, sent.ToWalletId, sent.Status));
    }

    [Fact]
    public async Task The_other_party_sees_the_same_transfer_in_its_own_history()
    {
        var sender = await OpenWalletAsync(factory);
        var recipient = await OpenWalletAsync(factory);
        var bystander = await OpenWalletAsync(factory);
        using var client = factory.CreateClient();
        await factory.FundAsync(client, sender, 10_000, "seed");

        var transferId = await TransferAsync(client, sender, recipient, 500, "t1");

        // Still being screened: the sender lists it, the recipient not yet (nothing has reached its wallet).
        Assert.Equal(transferId, Assert.Single((await client.GetFromJsonAsync<TransferLine[]>($"/api/wallets/{sender}/transfers"))!).TransferId);
        Assert.Empty((await client.GetFromJsonAsync<TransferLine[]>($"/api/wallets/{recipient}/transfers"))!);

        await SendAsync(factory, new CompleteTransferCommand(transferId));

        var ofRecipient = await client.GetFromJsonAsync<TransferLine[]>($"/api/wallets/{recipient}/transfers");
        var ofBystander = await client.GetFromJsonAsync<TransferLine[]>($"/api/wallets/{bystander}/transfers");
        var line = Assert.Single(ofRecipient!);
        Assert.Equal((transferId, sender, recipient, 500L, "Completed"), (line.TransferId, line.FromWalletId, line.ToWalletId, line.Amount, line.Status));
        Assert.Empty(ofBystander!);
    }

    [Fact]
    public async Task Withdrawals_are_listed_newest_first_page_by_page()
    {
        var walletId = await OpenWalletAsync(factory);
        var otherWallet = await OpenWalletAsync(factory);
        using var client = factory.CreateClient();
        await factory.FundAsync(client, walletId, 10_000, "seed");
        await factory.FundAsync(client, otherWallet, 10_000, "seed-other");

        var first = await WithdrawAsync(client, walletId, 100, "w1");
        var second = await WithdrawAsync(client, walletId, 200, "w2");
        var third = await WithdrawAsync(client, walletId, 300, "w3");
        await WithdrawAsync(client, otherWallet, 400, "w4"); // another wallet's: never listed

        var page1 = await client.GetFromJsonAsync<WithdrawalLine[]>($"/api/wallets/{walletId}/withdrawals?limit=2");
        var page2 = await client.GetFromJsonAsync<WithdrawalLine[]>($"/api/wallets/{walletId}/withdrawals?limit=2&offset=2");

        Assert.Equal([third, second], page1!.Select(line => line.WithdrawalId));
        Assert.Equal([first], page2!.Select(line => line.WithdrawalId));
        Assert.Equal(new WithdrawalLine(third, walletId, 300, "BDT", "PayoutPending", null, page1[0].CreatedOn, page1[0].UpdatedOn), page1[0]);
    }

    [Theory]
    [InlineData("transfers?limit=0")]
    [InlineData("transfers?limit=501")]
    [InlineData("transfers?offset=-1")]
    [InlineData("withdrawals?limit=0")]
    [InlineData("withdrawals?limit=501")]
    [InlineData("withdrawals?offset=-1")]
    public async Task A_limit_or_offset_out_of_range_is_400(string query)
    {
        var walletId = await OpenWalletAsync(factory);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri($"/api/wallets/{walletId}/{query}", UriKind.Relative));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData("transfers")]
    [InlineData("withdrawals")]
    public async Task The_history_of_an_unknown_wallet_is_404(string list)
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri($"/api/wallets/{Guid.NewGuid()}/{list}", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ---- helpers (shared with WalletHistoryOwnershipApiTests) ----------------------------------------

    internal static async Task<Guid> OpenWalletAsync(WalletAPIFactory factory, string? ownerId = null)
    {
        var result = await SendAsync(factory, new OpenWalletCommand(Guid.NewGuid(), DateTime.UtcNow, ownerId));
        return result.Value;
    }

    internal static async Task<TResponse> SendAsync<TResponse>(WalletAPIFactory factory, IRequest<TResponse> request)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMediator>().Send(request);
    }

    internal static async Task<Guid> TransferAsync(HttpClient client, Guid from, Guid to, long amount, string key)
    {
        using var response = await PostAsync(client, "/api/transfers", new { fromWalletId = from, toWalletId = to, amount }, key);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("transferId").GetGuid();
    }

    internal static async Task<Guid> WithdrawAsync(HttpClient client, Guid walletId, long amount, string key)
    {
        using var response = await PostAsync(client, "/api/withdrawals", new { walletId, amount, bankAccountRef = "OK-1" }, key);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("withdrawalId").GetGuid();
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, object body, string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative)) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request);
    }

    internal sealed record TransferLine(
        Guid TransferId, Guid FromWalletId, Guid ToWalletId, long Amount, string Currency, string Status,
        string? RejectionReason, DateTime CreatedOn, DateTime UpdatedOn);

    internal sealed record WithdrawalLine(
        Guid WithdrawalId, Guid WalletId, long Amount, string Currency, string Status, string? FailureReason,
        DateTime CreatedOn, DateTime UpdatedOn);
}

/// <summary>The history lists with auth on: the wallet's owner and <c>wallet:read</c> only, like the ledger; 403 otherwise.</summary>
public class WalletHistoryOwnershipApiTests(AuthEnabledTests.Factory factory) : IClassFixture<AuthEnabledTests.Factory>
{
    private readonly string _alice = $"alice-{Guid.NewGuid():N}";
    private readonly string _bob = $"bob-{Guid.NewGuid():N}";
    private readonly string _mallory = $"mallory-{Guid.NewGuid():N}";

    [Fact]
    public async Task Each_side_reads_its_own_history_and_a_stranger_is_forbidden()
    {
        var aliceWallet = await WalletHistoryApiTests.OpenWalletAsync(factory, _alice);
        var bobWallet = await WalletHistoryApiTests.OpenWalletAsync(factory, _bob);
        using var alice = Client(_alice);
        using var bob = Client(_bob);
        using var mallory = Client(_mallory);
        using var reader = Client(_mallory, "wallet:read");
        await factory.FundAsync(alice, aliceWallet, 10_000, "seed");
        var transferId = await WalletHistoryApiTests.TransferAsync(alice, aliceWallet, bobWallet, 100, "t1");
        var withdrawalId = await WalletHistoryApiTests.WithdrawAsync(alice, aliceWallet, 100, "w1");
        await WalletHistoryApiTests.SendAsync(factory, new CompleteTransferCommand(transferId)); // Bob lists it once credited

        var aliceTransfers = await alice.GetFromJsonAsync<WalletHistoryApiTests.TransferLine[]>($"/api/wallets/{aliceWallet}/transfers");
        var bobTransfers = await bob.GetFromJsonAsync<WalletHistoryApiTests.TransferLine[]>($"/api/wallets/{bobWallet}/transfers");
        var aliceWithdrawals = await alice.GetFromJsonAsync<WalletHistoryApiTests.WithdrawalLine[]>($"/api/wallets/{aliceWallet}/withdrawals");
        using var readerTransfers = await reader.GetAsync(Uri($"/api/wallets/{aliceWallet}/transfers"));
        using var readerWithdrawals = await reader.GetAsync(Uri($"/api/wallets/{aliceWallet}/withdrawals"));

        // The recipient follows the transfer from its own wallet, never through the sender's history.
        using var bobOnAlice = await bob.GetAsync(Uri($"/api/wallets/{aliceWallet}/transfers"));
        using var malloryTransfers = await mallory.GetAsync(Uri($"/api/wallets/{aliceWallet}/transfers"));
        using var malloryWithdrawals = await mallory.GetAsync(Uri($"/api/wallets/{aliceWallet}/withdrawals"));

        Assert.Equal(transferId, Assert.Single(aliceTransfers!).TransferId);
        Assert.Equal(transferId, Assert.Single(bobTransfers!).TransferId);
        Assert.Equal(withdrawalId, Assert.Single(aliceWithdrawals!).WithdrawalId);
        Assert.Equal(HttpStatusCode.OK, readerTransfers.StatusCode);
        Assert.Equal(HttpStatusCode.OK, readerWithdrawals.StatusCode);
        AssertForbidden(bobOnAlice);
        AssertForbidden(malloryTransfers);
        AssertForbidden(malloryWithdrawals);
    }

    private static Uri Uri(string path) => new(path, UriKind.Relative);

    private static void AssertForbidden(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    private HttpClient Client(string subject, params string[] permissions)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", factory.Token(AuthEnabledTests.Audience, subject: subject, permissions: permissions));
        return client;
    }
}
