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
using Wallet.Infrastructure.Persistence;

namespace Wallet.API.Tests;

/// <summary>
/// The <c>Idempotency-Key</c> contract beyond the plain replay (microservices/Wallet/docs/api.md, "Idempotency"): one
/// card charge request per key, expired keys, and the replay of the asynchronous answers.
/// </summary>
public class IdempotencyApiTests(WalletAPIFactory factory) : IClassFixture<WalletAPIFactory>
{
    [Fact]
    public async Task Every_new_top_up_requests_one_card_charge_and_a_replay_none()
    {
        var walletId = await OpenWalletAsync();
        using var client = factory.CreateClient();

        using var a = await TopUpAsync(client, walletId, 1_000, "a");
        using var replay = await TopUpAsync(client, walletId, 1_000, "a");
        using var b = await TopUpAsync(client, walletId, 1_000, "b");

        Assert.All([a, replay, b], response => Assert.Equal(HttpStatusCode.Accepted, response.StatusCode));
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues("Idempotency-Replayed")));
        Assert.Equal(2, await ChargeRequestsAsync(walletId));
    }

    [Fact]
    public async Task A_replay_after_the_card_answered_still_answers_the_original_202()
    {
        var walletId = await OpenWalletAsync();
        using var client = factory.CreateClient();
        using var first = await TopUpAsync(client, walletId, 5_000, "answered");
        var topUpId = await factory.ApproveTopUpAsync(first, 5_000);

        using var replay = await TopUpAsync(client, walletId, 5_000, "answered");

        Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues("Idempotency-Replayed")));
        Assert.Equal(new TopUpBody(topUpId, "Pending"), await replay.Content.ReadFromJsonAsync<TopUpBody>());
        Assert.Equal($"/api/top-ups/{topUpId}", replay.Headers.Location?.OriginalString);
        Assert.Equal(5_000, await BalanceAsync(client, walletId));
    }

    [Fact]
    public async Task An_expired_key_no_longer_replays_and_is_a_new_request()
    {
        var walletId = await OpenWalletAsync();
        using var client = factory.CreateClient();
        using var first = await TopUpAsync(client, walletId, 5_000, "yesterday");
        await ExpireAsync($"top-up:{walletId}:yesterday");

        using var again = await TopUpAsync(client, walletId, 5_000, "yesterday");

        Assert.Equal(HttpStatusCode.Accepted, again.StatusCode);
        Assert.False(again.Headers.Contains("Idempotency-Replayed"));
        Assert.NotEqual(
            (await first.Content.ReadFromJsonAsync<TopUpBody>())!.TopUpId,
            (await again.Content.ReadFromJsonAsync<TopUpBody>())!.TopUpId);
        Assert.Equal(2, await ChargeRequestsAsync(walletId));
    }

    [Fact]
    public async Task An_expired_transfer_key_with_another_body_is_not_422()
    {
        var sender = await OpenWalletAsync();
        var recipient = await OpenWalletAsync();
        using var client = factory.CreateClient();
        await factory.FundAsync(client, sender, 10_000, "seed");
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
        await factory.FundAsync(client, walletId, 10_000, "seed");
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
        Assert.False(options.Cleanup.Enabled);
        Assert.DoesNotContain(factory.Services.GetServices<IHostedService>(), service => service is IdempotencyKeyCleanupService);
    }

    private async Task<int> ChargeRequestsAsync(Guid walletId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var messages = await scope.ServiceProvider.GetRequiredService<WalletDbContext>().Set<Mehedi.EventBus.Outbox.OutboxMessage>()
            .Where(message => message.EventName == "wallet.card-charge-requested.v1")
            .ToListAsync();
        return messages.Count(message => message.Payload.Contains($"\"walletId\":\"{walletId}\"", StringComparison.Ordinal));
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

    private sealed record TopUpBody(Guid TopUpId, string Status);
}
