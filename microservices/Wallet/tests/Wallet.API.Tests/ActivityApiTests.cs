using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wallet.Application.Abstractions.Activity;
using Wallet.Application.UseCases.Activity;

namespace Wallet.API.Tests;

/// <summary>
/// <c>GET /api/wallets/{walletId}/activity</c> (microservices/Wallet/docs/api.md) against an in-memory feed store:
/// paging with the opaque token, 400/404/503, and, with auth on, the owner check (403).
/// </summary>
public class ActivityApiTests(ActivityApiTests.Factory factory) : IClassFixture<ActivityApiTests.Factory>
{
    private static readonly DateTime Start = new(2026, 11, 30, 23, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task The_feed_is_paged_newest_first_until_the_token_runs_out()
    {
        var walletId = await WalletHistoryApiTests.OpenWalletAsync(factory);
        var events = Enumerable.Range(0, 5).Select(i => factory.Store.Add(walletId, Start.AddMinutes(30 * i), 100 * (i + 1))).ToList();
        using var client = factory.CreateClient();

        var first = await GetAsync(client, $"/api/wallets/{walletId}/activity?limit=2");
        var second = await GetAsync(client, $"/api/wallets/{walletId}/activity?limit=2&pageState={first.NextPageState}");
        var third = await GetAsync(client, $"/api/wallets/{walletId}/activity?limit=2&pageState={second.NextPageState}");

        Assert.Equal([events[4], events[3]], first.Items.Select(item => item.EventId));
        Assert.Equal([events[2], events[1]], second.Items.Select(item => item.EventId));
        Assert.Equal([events[0]], third.Items.Select(item => item.EventId));
        Assert.Null(third.NextPageState);
        var newest = first.Items[0];
        Assert.Equal(("topped-up", 500L, 500L, "BDT"), (newest.Kind, newest.Amount, newest.BalanceChange, newest.Currency));
    }

    [Fact]
    public async Task A_wallet_without_activity_has_an_empty_feed()
    {
        var walletId = await WalletHistoryApiTests.OpenWalletAsync(factory);
        using var client = factory.CreateClient();

        var page = await GetAsync(client, $"/api/wallets/{walletId}/activity");

        Assert.Empty(page.Items);
        Assert.Null(page.NextPageState);
    }

    [Fact]
    public async Task An_unknown_wallet_is_404()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri($"/api/wallets/{Guid.NewGuid()}/activity", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("limit=0")]
    [InlineData("limit=501")]
    [InlineData("pageState=not-a-token")]
    public async Task A_bad_limit_or_token_is_400(string query)
    {
        var walletId = await WalletHistoryApiTests.OpenWalletAsync(factory);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri($"/api/wallets/{walletId}/activity?{query}", UriKind.Relative));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task A_token_of_another_wallet_is_400_with_a_reason()
    {
        var mine = await WalletHistoryApiTests.OpenWalletAsync(factory);
        var other = await WalletHistoryApiTests.OpenWalletAsync(factory);
        var token = WalletActivityPageToken.Encode(other, new WalletActivityPosition(202612, null));
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri($"/api/wallets/{mine}/activity?pageState={token}", UriKind.Relative));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("another wallet", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_store_that_is_down_is_503()
    {
        var walletId = await WalletHistoryApiTests.OpenWalletAsync(factory);
        factory.Store.DownFor(walletId);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri($"/api/wallets/{walletId}/activity", UriKind.Relative));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(WalletActivityMessages.Unavailable, problem.GetProperty("detail").GetString());
    }

    /// <summary>The Testing defaults (no feed store configured): the feed is off, and says so.</summary>
    public class TurnedOff(WalletAPIFactory plain) : IClassFixture<WalletAPIFactory>
    {
        [Fact]
        public async Task A_deployment_without_the_feed_answers_503_with_a_clear_problem()
        {
            var walletId = await WalletHistoryApiTests.OpenWalletAsync(plain);
            using var client = plain.CreateClient();

            using var response = await client.GetAsync(new Uri($"/api/wallets/{walletId}/activity", UriKind.Relative));

            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Null(response.Headers.RetryAfter);
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("The activity feed is turned off.", problem.GetProperty("title").GetString());
            Assert.Equal(WalletActivityMessages.TurnedOff, problem.GetProperty("detail").GetString());
        }
    }

    /// <summary>With Chabi auth on: the owner and operators read the feed, anyone else is 403 and the store is not read.</summary>
    public class Ownership(Ownership.AuthFactory factory) : IClassFixture<Ownership.AuthFactory>
    {
        [Fact]
        public async Task The_owner_and_an_operator_read_the_feed_and_a_stranger_is_403()
        {
            var alice = $"alice-{Guid.NewGuid():N}";
            var walletId = await WalletHistoryApiTests.OpenWalletAsync(factory, alice);
            factory.Store.Add(walletId, Start, 100);

            using var owner = Client(alice);
            using var reader = Client("ops-1", "wallet:read");
            using var stranger = Client($"mallory-{Guid.NewGuid():N}");

            Assert.Single((await GetAsync(owner, $"/api/wallets/{walletId}/activity")).Items);
            Assert.Single((await GetAsync(reader, $"/api/wallets/{walletId}/activity")).Items);
            var reads = factory.Store.Reads;
            using var forbidden = await stranger.GetAsync(new Uri($"/api/wallets/{walletId}/activity", UriKind.Relative));
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
            Assert.Equal(reads, factory.Store.Reads);
        }

        private HttpClient Client(string subject, params string[] permissions)
        {
            var client = factory.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
                "Bearer", factory.Token(AuthEnabledTests.Audience, subject: subject, permissions: permissions));
            return client;
        }

        public sealed class AuthFactory : AuthEnabledTests.Factory
        {
            public FakeActivityStore Store { get; } = new();

            protected override void ConfigureWebHost(IWebHostBuilder builder)
            {
                base.ConfigureWebHost(builder);
                builder.ConfigureTestServices(services => services.Replace(ServiceDescriptor.Singleton<IWalletActivityStore>(Store)));
            }
        }
    }

    private static async Task<Page> GetAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(new Uri(path, UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Page>())!;
    }

    private sealed record Page(List<Item> Items, string? NextPageState);

    private sealed record Item(Guid EventId, DateTime OccurredAt, string Kind, Guid ReferenceId, long Amount, long BalanceChange, string Currency);

    /// <summary>Wallet.API with the feed's store replaced by <see cref="FakeActivityStore"/>.</summary>
    public sealed class Factory : WalletAPIFactory
    {
        public FakeActivityStore Store { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services.Replace(ServiceDescriptor.Singleton<IWalletActivityStore>(Store)));
        }
    }
}

/// <summary>
/// The feed in memory: entries newest first; a position's cursor is the index of the next entry (the real store keeps
/// the driver's paging state there, per month).
/// </summary>
public sealed class FakeActivityStore : IWalletActivityStore
{
    private readonly ConcurrentDictionary<Guid, List<WalletActivityEntry>> _entries = new();
    private readonly ConcurrentDictionary<Guid, bool> _down = new();
    private int _reads;

    public bool IsEnabled => true;

    public int Reads => Volatile.Read(ref _reads);

    public Guid Add(Guid walletId, DateTime at, long amount)
    {
        var entry = new WalletActivityEntry(walletId, Guid.NewGuid(), at, WalletActivityKind.ToppedUp, Guid.NewGuid(), null,
            amount, amount, "BDT", null, null);
        var list = _entries.GetOrAdd(walletId, _ => []);
        lock (list)
        {
            list.Add(entry);
        }

        return entry.EventId;
    }

    public void DownFor(Guid walletId) => _down[walletId] = true;

    public Task AppendAsync(IReadOnlyList<WalletActivityEntry> entries, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task<WalletActivityPage> ReadAsync(Guid walletId, int limit, WalletActivityPosition? from, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _reads);
        if (_down.ContainsKey(walletId))
        {
            throw new WalletActivityStoreUnavailableException("down");
        }

        var all = _entries.TryGetValue(walletId, out var list)
            ? list.OrderByDescending(e => e.OccurredAt).ThenBy(e => e.EventId).ToList()
            : [];
        var start = from?.Cursor is { } cursor ? BinaryPrimitives.ReadInt32BigEndian(cursor) : 0;
        var page = all.Skip(start).Take(limit).ToList();
        var nextIndex = start + page.Count;
        WalletActivityPosition? next = nextIndex < all.Count
            ? new WalletActivityPosition(all[nextIndex].Month, BitConverterBigEndian(nextIndex))
            : null;
        return Task.FromResult(new WalletActivityPage(page, next));
    }

    private static byte[] BitConverterBigEndian(int value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        return bytes;
    }
}
