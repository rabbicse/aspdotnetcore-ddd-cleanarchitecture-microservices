using System.Net;
using System.Net.Http.Json;
using Mehedi.Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Wallet.Application.Abstractions;
using Wallet.Application.Idempotency;
using Wallet.Application.UseCases.Wallets.Commands;
using Wallet.Infrastructure.Payments;
using Wallet.Infrastructure.Persistence;

namespace Wallet.API.Tests;

/// <summary>
/// The <c>Idempotency-Key</c> contract beyond the plain replay (microservices/Wallet/docs/api.md, "Idempotency"): a key
/// still in flight, a top-up resumed after its request died, expired keys, and the card charged once.
/// </summary>
public class IdempotencyApiTests(WalletAPIFactory factory) : IClassFixture<WalletAPIFactory>
{
    [Fact]
    public async Task A_top_up_whose_key_is_still_in_flight_is_409_with_retry_after_and_charges_nothing()
    {
        var walletId = await OpenWalletAsync();
        await SeedInFlightAsync(walletId, 5_000, "busy", Guid.NewGuid(), startedAgo: TimeSpan.FromSeconds(1));
        var charges = Gateway.ChargeCount;
        using var client = factory.CreateClient();

        using var response = await TopUpAsync(client, walletId, 5_000, "busy");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.NotNull(response.Headers.RetryAfter);
        Assert.Equal(charges, Gateway.ChargeCount);
        Assert.Equal(0, await BalanceAsync(client, walletId));
    }

    [Fact]
    public async Task A_top_up_left_in_flight_is_resumed_with_its_top_up_id_and_the_card_is_charged_once()
    {
        var walletId = await OpenWalletAsync();
        var topUpId = Guid.NewGuid();
        // The first request charged the card, then died before the credit committed.
        await Gateway.ChargeAsync(topUpId, 5_000, "BDT", CancellationToken.None);
        await SeedInFlightAsync(walletId, 5_000, "crashed", topUpId, startedAgo: TimeSpan.FromMinutes(5));
        var charges = Gateway.ChargeCount;
        using var client = factory.CreateClient();

        using var resumed = await TopUpAsync(client, walletId, 5_000, "crashed");
        using var replayed = await TopUpAsync(client, walletId, 5_000, "crashed");

        Assert.Equal(HttpStatusCode.Created, resumed.StatusCode);
        Assert.Equal(topUpId, (await resumed.Content.ReadFromJsonAsync<TopUpBody>())!.TopUpId);
        Assert.Equal("true", Assert.Single(replayed.Headers.GetValues("Idempotency-Replayed")));
        Assert.Equal(charges, Gateway.ChargeCount); // the gateway knew the top-up id: no second charge
        Assert.Equal(5_000, await BalanceAsync(client, walletId));
        Assert.Single((await client.GetFromJsonAsync<LedgerLine[]>($"/api/wallets/{walletId}/ledger"))!);
    }

    [Fact]
    public async Task Every_new_top_up_charges_the_card_once_and_a_replay_never()
    {
        var walletId = await OpenWalletAsync();
        var charges = Gateway.ChargeCount;
        using var client = factory.CreateClient();

        (await TopUpAsync(client, walletId, 1_000, "a")).Dispose();
        (await TopUpAsync(client, walletId, 1_000, "a")).Dispose();
        (await TopUpAsync(client, walletId, 1_000, "b")).Dispose();

        Assert.Equal(charges + 2, Gateway.ChargeCount);
        Assert.Equal(2_000, await BalanceAsync(client, walletId));
    }

    [Fact]
    public async Task An_expired_key_no_longer_replays_and_is_a_new_request()
    {
        var walletId = await OpenWalletAsync();
        using var client = factory.CreateClient();
        using var first = await TopUpAsync(client, walletId, 5_000, "yesterday");
        await ExpireAsync($"top-up:{walletId}:yesterday");

        using var again = await TopUpAsync(client, walletId, 5_000, "yesterday");

        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
        Assert.False(again.Headers.Contains("Idempotency-Replayed"));
        Assert.NotEqual(
            (await first.Content.ReadFromJsonAsync<TopUpBody>())!.TopUpId,
            (await again.Content.ReadFromJsonAsync<TopUpBody>())!.TopUpId);
        Assert.Equal(10_000, await BalanceAsync(client, walletId));
    }

    [Fact]
    public async Task An_expired_transfer_key_with_another_body_is_not_422()
    {
        var sender = await OpenWalletAsync();
        var recipient = await OpenWalletAsync();
        using var client = factory.CreateClient();
        (await TopUpAsync(client, sender, 10_000, "seed")).Dispose();
        (await PostAsync(client, "/api/transfers", new { fromWalletId = sender, toWalletId = recipient, amount = 1_000 }, "t")).Dispose();
        await ExpireAsync($"transfer:{sender}:t");

        using var other = await PostAsync(client, "/api/transfers", new { fromWalletId = sender, toWalletId = recipient, amount = 2_000 }, "t");

        Assert.Equal(HttpStatusCode.Accepted, other.StatusCode);
    }

    [Fact]
    public async Task A_repeated_withdrawal_is_replayed_and_holds_once()
    {
        var walletId = await OpenWalletAsync();
        using var client = factory.CreateClient();
        (await TopUpAsync(client, walletId, 10_000, "seed")).Dispose();
        var body = new { walletId, amount = 4_000, bankAccountRef = "bank-ref-1" };

        using var first = await PostAsync(client, "/api/withdrawals", body, "w-1");
        using var second = await PostAsync(client, "/api/withdrawals", body, "w-1");
        using var different = await PostAsync(client, "/api/withdrawals", body with { amount = 5_000 }, "w-1");

        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        Assert.Equal("true", Assert.Single(second.Headers.GetValues("Idempotency-Replayed")));
        Assert.Equal(first.Headers.Location, second.Headers.Location);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, different.StatusCode);
        var wallet = await client.GetFromJsonAsync<System.Text.Json.JsonElement>($"/api/wallets/{walletId}");
        Assert.Equal(6_000, wallet.GetProperty("availableBalance").GetInt64());
    }

    [Fact]
    public void Keys_live_24_hours_by_default_and_the_cleanup_is_off_in_testing()
    {
        var options = factory.Services.GetRequiredService<IOptions<IdempotencyOptions>>().Value;

        Assert.Equal(TimeSpan.FromHours(24), options.KeyLifetime);
        Assert.Equal(TimeSpan.FromSeconds(30), options.InFlightLease);
        Assert.False(options.Cleanup.Enabled);
        Assert.DoesNotContain(factory.Services.GetServices<IHostedService>(), service => service is IdempotencyKeyCleanupService);
    }

    private FakeCardGateway Gateway => factory.Services.GetRequiredService<FakeCardGateway>();

    private async Task SeedInFlightAsync(Guid walletId, long amount, string key, Guid topUpId, TimeSpan startedAgo)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IIdempotencyStore>().Add(IdempotencyRecord.InFlight(
            IdempotencyKeys.Scope(TopUpWalletCommand.Operation, walletId, key),
            IdempotencyKeys.Hash(new { WalletId = walletId, Amount = amount }),
            topUpId,
            DateTime.UtcNow - startedAgo,
            TimeSpan.FromHours(24),
            TimeSpan.FromSeconds(30)));
        await scope.ServiceProvider.GetRequiredService<Mehedi.Core.SharedKernel.IUnitOfWork>().SaveChangesAsync();
    }

    private async Task ExpireAsync(string scopedKey)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var expired = DateTime.UtcNow.AddMinutes(-1);
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<WalletDbContext>().Set<IdempotencyRecord>()
            .Where(record => record.Key == scopedKey)
            .ExecuteUpdateAsync(set => set.SetProperty(record => record.ExpiresOn, expired)));
    }

    private async Task<Guid> OpenWalletAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<IMediator>().Send(new OpenWalletCommand(Guid.NewGuid(), DateTime.UtcNow));
        return result.Value;
    }

    private static async Task<long> BalanceAsync(HttpClient client, Guid walletId) =>
        (await client.GetFromJsonAsync<System.Text.Json.JsonElement>($"/api/wallets/{walletId}")).GetProperty("balance").GetInt64();

    private static Task<HttpResponseMessage> TopUpAsync(HttpClient client, Guid walletId, long amount, string key) =>
        PostAsync(client, $"/api/wallets/{walletId}/top-ups", new { amount }, key);

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, object body, string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(path, UriKind.Relative))
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.Add("Idempotency-Key", key);
        return await client.SendAsync(request);
    }

    private sealed record TopUpBody(Guid TopUpId, Guid WalletId, long Amount, string Currency, long Balance, long AvailableBalance);

    private sealed record LedgerLine(Guid EntryId, Guid PostingId, string Kind, long Amount, DateTime CreatedOn);
}
