using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Mehedi.Mediator;
using Microsoft.Extensions.DependencyInjection;
using Wallet.Application.UseCases.Wallets.Commands;

namespace Wallet.API.Tests;

/// <summary>
/// Ownership with Chabi auth on (microservices/Wallet/docs/api.md, "Auth"): a wallet is for the user KYC recorded as
/// the customer's owner (the token's <c>sub</c>) and for operators (<c>wallet:read</c> reads, <c>wallet:operate</c>
/// also moves money). Everyone else gets 403 problem details. Wallets are opened as Wallet.Worker opens them.
/// </summary>
public class OwnershipApiTests(AuthEnabledTests.Factory factory) : IClassFixture<AuthEnabledTests.Factory>
{
    private const string Reader = "wallet:read";
    private const string Operate = "wallet:operate";

    // Unique per test: the factory (and its database) is shared by the class.
    private readonly string _alice = $"alice-{Guid.NewGuid():N}";
    private readonly string _bob = $"bob-{Guid.NewGuid():N}";
    private readonly string _mallory = $"mallory-{Guid.NewGuid():N}";

    [Fact]
    public async Task The_owner_reads_their_wallet_and_ledger_and_a_stranger_is_forbidden()
    {
        var (walletId, _) = await OpenWalletAsync(_alice);
        using var owner = Client(_alice);
        using var stranger = Client(_mallory);
        using var reader = Client(_mallory, Reader);

        using var ownerWallet = await owner.GetAsync(Uri($"/api/wallets/{walletId}"));
        using var ownerLedger = await owner.GetAsync(Uri($"/api/wallets/{walletId}/ledger"));
        using var strangerWallet = await stranger.GetAsync(Uri($"/api/wallets/{walletId}"));
        using var strangerLedger = await stranger.GetAsync(Uri($"/api/wallets/{walletId}/ledger"));
        using var readerWallet = await reader.GetAsync(Uri($"/api/wallets/{walletId}"));

        Assert.Equal(HttpStatusCode.OK, ownerWallet.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ownerLedger.StatusCode);
        Assert.Equal(HttpStatusCode.OK, readerWallet.StatusCode);
        AssertForbidden(strangerWallet);
        AssertForbidden(strangerLedger);
    }

    [Fact]
    public async Task An_unknown_wallet_is_404_for_anyone()
    {
        using var stranger = Client(_mallory);

        using var response = await stranger.GetAsync(Uri($"/api/wallets/{Guid.NewGuid()}"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task My_wallet_is_the_one_kyc_recorded_for_my_sub()
    {
        var (walletId, _) = await OpenWalletAsync(_alice);
        using var owner = Client(_alice);
        using var nobody = Client(_bob);

        var mine = await owner.GetFromJsonAsync<JsonElement>(Uri("/api/wallets/me"));
        using var none = await nobody.GetAsync(Uri("/api/wallets/me"));

        Assert.Equal(walletId, mine.GetProperty("walletId").GetGuid());
        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
        Assert.Equal("application/problem+json", none.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task A_lookup_by_customer_shows_a_stranger_only_the_id_and_currency()
    {
        var (walletId, customerId) = await OpenWalletAsync(_alice);
        using var owner = Client(_alice);
        using var stranger = Client(_mallory);
        using var reader = Client(_mallory, Reader);

        var strangerView = await stranger.GetFromJsonAsync<JsonElement>(Uri($"/api/wallets?customerId={customerId}"));
        var ownerView = await owner.GetFromJsonAsync<JsonElement>(Uri($"/api/wallets?customerId={customerId}"));
        var readerView = await reader.GetFromJsonAsync<JsonElement>(Uri($"/api/wallets?customerId={customerId}"));

        Assert.Equal(
            ["currency", "customerId", "walletId"],
            strangerView.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(walletId, strangerView.GetProperty("walletId").GetGuid());
        Assert.Equal(customerId, strangerView.GetProperty("customerId").GetGuid());
        Assert.Equal("BDT", strangerView.GetProperty("currency").GetString());
        Assert.True(ownerView.TryGetProperty("balance", out _));
        Assert.True(readerView.TryGetProperty("availableBalance", out _));
    }

    [Fact]
    public async Task Only_the_owner_or_a_wallet_operator_tops_up()
    {
        var (walletId, _) = await OpenWalletAsync(_alice);
        using var owner = Client(_alice);
        using var stranger = Client(_mallory);
        using var reader = Client(_mallory, Reader);
        using var operatorClient = Client(_mallory, Operate);

        using var byStranger = await TopUpAsync(stranger, walletId, 1_000, "k1");
        using var byReader = await TopUpAsync(reader, walletId, 1_000, "k2");
        using var byOwner = await TopUpAsync(owner, walletId, 1_000, "k3");
        using var byOperator = await TopUpAsync(operatorClient, walletId, 1_000, "k4");

        AssertForbidden(byStranger);
        AssertForbidden(byReader);
        Assert.Equal(HttpStatusCode.Accepted, byOwner.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, byOperator.StatusCode);
    }

    [Fact]
    public async Task Only_the_owner_or_a_wallet_reader_follows_a_top_up()
    {
        var (walletId, _) = await OpenWalletAsync(_alice);
        using var alice = Client(_alice);
        using var mallory = Client(_mallory);
        using var reader = Client(_mallory, Reader);
        using var accepted = await TopUpAsync(alice, walletId, 1_000, "follow");
        var topUpId = (await accepted.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("topUpId").GetGuid();

        using var byOwner = await alice.GetAsync(Uri($"/api/top-ups/{topUpId}"));
        using var byReader = await reader.GetAsync(Uri($"/api/top-ups/{topUpId}"));
        using var byStranger = await mallory.GetAsync(Uri($"/api/top-ups/{topUpId}"));
        using var unknown = await alice.GetAsync(Uri($"/api/top-ups/{Guid.NewGuid()}"));

        Assert.Equal(HttpStatusCode.OK, byOwner.StatusCode);
        Assert.Equal(HttpStatusCode.OK, byReader.StatusCode);
        AssertForbidden(byStranger);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task A_replayed_key_never_shows_a_stranger_the_owners_answer()
    {
        var (walletId, _) = await OpenWalletAsync(_alice);
        using var owner = Client(_alice);
        using var stranger = Client(_mallory);
        (await TopUpAsync(owner, walletId, 1_000, "shared-key")).Dispose();

        using var replay = await TopUpAsync(stranger, walletId, 1_000, "shared-key");

        AssertForbidden(replay);
        Assert.False(replay.Headers.Contains("Idempotency-Replayed"));
    }

    [Fact]
    public async Task Transfers_go_from_my_wallet_to_anyones_and_both_sides_can_follow_them()
    {
        var (aliceWallet, _) = await OpenWalletAsync(_alice);
        var (bobWallet, _) = await OpenWalletAsync(_bob);
        using var alice = Client(_alice);
        using var bob = Client(_bob);
        using var mallory = Client(_mallory);
        await factory.FundAsync(alice, aliceWallet, 10_000, "seed");

        using var stolen = await PostAsync(mallory, "/api/transfers", new { fromWalletId = aliceWallet, toWalletId = bobWallet, amount = 100 }, "t1");
        using var sent = await PostAsync(alice, "/api/transfers", new { fromWalletId = aliceWallet, toWalletId = bobWallet, amount = 100 }, "t2");
        var transferId = (await sent.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("transferId").GetGuid();

        using var bySender = await alice.GetAsync(Uri($"/api/transfers/{transferId}"));
        using var byRecipient = await bob.GetAsync(Uri($"/api/transfers/{transferId}"));
        using var byStranger = await mallory.GetAsync(Uri($"/api/transfers/{transferId}"));

        AssertForbidden(stolen);
        Assert.Equal(HttpStatusCode.Accepted, sent.StatusCode);
        Assert.Equal(HttpStatusCode.OK, bySender.StatusCode);
        Assert.Equal(HttpStatusCode.OK, byRecipient.StatusCode);
        AssertForbidden(byStranger);
    }

    [Fact]
    public async Task Only_the_owner_withdraws_and_follows_the_withdrawal()
    {
        var (walletId, _) = await OpenWalletAsync(_alice);
        using var alice = Client(_alice);
        using var mallory = Client(_mallory);
        using var reader = Client(_mallory, Reader);
        await factory.FundAsync(alice, walletId, 10_000, "seed");

        using var stolen = await PostAsync(mallory, "/api/withdrawals", new { walletId, amount = 100, bankAccountRef = "bank-ref" }, "w1");
        using var withdrawn = await PostAsync(alice, "/api/withdrawals", new { walletId, amount = 100, bankAccountRef = "bank-ref" }, "w2");
        var withdrawalId = (await withdrawn.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("withdrawalId").GetGuid();

        using var byOwner = await alice.GetAsync(Uri($"/api/withdrawals/{withdrawalId}"));
        using var byReader = await reader.GetAsync(Uri($"/api/withdrawals/{withdrawalId}"));
        using var byStranger = await mallory.GetAsync(Uri($"/api/withdrawals/{withdrawalId}"));

        AssertForbidden(stolen);
        Assert.Equal(HttpStatusCode.Accepted, withdrawn.StatusCode);
        Assert.Equal(HttpStatusCode.OK, byOwner.StatusCode);
        Assert.Equal(HttpStatusCode.OK, byReader.StatusCode);
        AssertForbidden(byStranger);
    }

    [Fact]
    public async Task A_wallet_without_an_owner_is_for_operators_only()
    {
        var (walletId, _) = await OpenWalletAsync(ownerId: null);
        using var customer = Client(_alice);
        using var reader = Client(_mallory, Reader);

        using var byCustomer = await customer.GetAsync(Uri($"/api/wallets/{walletId}"));
        using var byReader = await reader.GetAsync(Uri($"/api/wallets/{walletId}"));

        AssertForbidden(byCustomer);
        Assert.Equal(HttpStatusCode.OK, byReader.StatusCode);
    }

    // ---- helpers --------------------------------------------------------------------------------

    private static Uri Uri(string path) => new(path, UriKind.Relative);

    private static void AssertForbidden(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    /// <summary>A client signed in as <paramref name="subject"/>: a customer, or an operator with <paramref name="permissions"/>.</summary>
    private HttpClient Client(string subject, params string[] permissions)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", factory.Token(AuthEnabledTests.Audience, subject: subject, permissions: permissions));
        return client;
    }

    private async Task<(Guid WalletId, Guid CustomerId)> OpenWalletAsync(string? ownerId)
    {
        var customerId = Guid.NewGuid();
        await using var scope = factory.Services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<IMediator>()
            .Send(new OpenWalletCommand(customerId, DateTime.UtcNow, ownerId));
        return (result.Value, customerId);
    }

    private static Task<HttpResponseMessage> TopUpAsync(HttpClient client, Guid walletId, long amount, string key) =>
        PostAsync(client, $"/api/wallets/{walletId}/top-ups", new { amount }, key);

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, object body, string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Uri(path)) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request);
    }
}
