using System.Net;
using System.Net.Http.Json;
using Mehedi.Mediator;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wallet.Application.Abstractions.ReadConsistency;
using Wallet.Application.UseCases.Wallets.Commands;

namespace Wallet.API.Tests;

/// <summary>
/// Read-your-writes over HTTP (microservices/Wallet/docs/api.md, "Reading your own writes"): a successful write answers
/// with <c>X-Read-After</c>, and a GET that sends it back waits for the standby first. The store here is SQLite, so the
/// PostgreSQL port is replaced by <see cref="FakeReadConsistency"/>.
/// </summary>
public sealed class ReadConsistencyApiTests(ReadConsistencyApiTests.Factory factory)
    : IClassFixture<ReadConsistencyApiTests.Factory>
{
    private const string Header = "X-Read-After";

    [Fact]
    public async Task A_write_answers_with_the_position_to_read_after()
    {
        factory.Port.Reset();
        var walletId = await OpenWalletAsync();
        using var client = factory.CreateClient();

        using var response = await TopUpAsync(client, walletId, "ryw-1");

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(FakeReadConsistency.WritePosition, Assert.Single(response.Headers.GetValues(Header)));
    }

    [Fact]
    public async Task A_refused_write_carries_no_position()
    {
        factory.Port.Reset();
        using var client = factory.CreateClient();

        using var response = await TopUpAsync(client, Guid.NewGuid(), "ryw-2");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.False(response.Headers.Contains(Header));
    }

    [Theory]
    [InlineData("nonsense")]
    [InlineData("0/1'; SELECT 1; --")]
    [InlineData("100000000/0")]
    [InlineData("0/1, 0/2")]
    [InlineData("wallet:0/1, wallet:0/2")]
    [InlineData("wallet:0/1,")]
    public async Task A_malformed_position_is_400_with_problem_details_and_waits_for_nothing(string value)
    {
        factory.Port.Reset();
        var walletId = await OpenWalletAsync();
        using var client = factory.CreateClient();

        using var response = await GetAsync(client, $"/api/wallets/{walletId}", value);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains(Header, await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Empty(factory.Port.Waits);
    }

    [Theory]
    [InlineData(ReplicaWaitOutcome.Reached)]
    [InlineData(ReplicaWaitOutcome.NotInRecovery)]
    [InlineData(ReplicaWaitOutcome.TimedOut)]
    [InlineData(ReplicaWaitOutcome.Failed)]
    public async Task A_read_after_a_write_waits_for_the_replica_and_answers_whatever_it_says(ReplicaWaitOutcome outcome)
    {
        factory.Port.Reset(outcome);
        var walletId = await OpenWalletAsync();
        using var client = factory.CreateClient();

        using var response = await GetAsync(client, $"/api/wallets/{walletId}", "0/16B3748");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(walletId, (await response.Content.ReadFromJsonAsync<WalletBody>())!.WalletId);
        Assert.Equal("0/16B3748", Assert.Single(factory.Port.Waits));
    }

    [Theory]
    [InlineData(ReplicaWaitOutcome.Reached, 2)]
    [InlineData(ReplicaWaitOutcome.TimedOut, 1)] // the first fallback sends the read to the primary: no second wait
    public async Task A_read_after_writes_on_two_shards_waits_for_each_shards_position(ReplicaWaitOutcome outcome, int waits)
    {
        factory.Port.Reset(outcome);
        var walletId = await OpenWalletAsync();
        using var client = factory.CreateClient();

        using var response = await GetAsync(client, $"/api/wallets/{walletId}", "wallet:0/16B3748, wallet_02:0/2A1F00");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new[] { "0/16B3748", "0/2A1F00" }[..waits], factory.Port.Waits);
    }

    [Fact]
    public async Task A_read_without_a_position_does_not_wait()
    {
        factory.Port.Reset();
        var walletId = await OpenWalletAsync();
        using var client = factory.CreateClient();

        using var response = await GetAsync(client, $"/api/wallets/{walletId}", value: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(factory.Port.Waits);
        Assert.False(response.Headers.Contains(Header));
    }

    private async Task<Guid> OpenWalletAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<IMediator>()
            .Send(new OpenWalletCommand(Guid.NewGuid(), DateTime.UtcNow));
        return result.Value;
    }

    private static async Task<HttpResponseMessage> TopUpAsync(HttpClient client, Guid walletId, string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"/api/wallets/{walletId}/top-ups", UriKind.Relative))
        {
            Content = JsonContent.Create(new { amount = 100 }),
        };
        request.Headers.Add("Idempotency-Key", $"{key}-{Guid.NewGuid():N}");
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, string path, string? value)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        if (value is not null)
        {
            request.Headers.TryAddWithoutValidation(Header, value);
        }

        return await client.SendAsync(request);
    }

    private sealed record WalletBody(Guid WalletId);

    /// <summary>Wallet.API on SQLite with the read-consistency port faked.</summary>
    public sealed class Factory : WalletAPIFactory
    {
        public FakeReadConsistency Port { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IReadConsistency>();
                services.AddSingleton<IReadConsistency>(Port);
            });
        }
    }

    /// <summary>Answers every write with <see cref="WritePosition"/> and every wait with a chosen outcome.</summary>
    public sealed class FakeReadConsistency : IReadConsistency
    {
        public const string WritePosition = "0/16B3748";

        private ReplicaWaitOutcome _outcome = ReplicaWaitOutcome.Reached;

        public List<string> Waits { get; } = [];

        public void Reset(ReplicaWaitOutcome outcome = ReplicaWaitOutcome.Reached)
        {
            _outcome = outcome;
            lock (Waits)
            {
                Waits.Clear();
            }
        }

        public Task<ReadPosition?> GetWritePositionAsync(CancellationToken cancellationToken) =>
            Task.FromResult(ReadPosition.TryParse(WritePosition, out var position) ? position : null);

        public Task<ReplicaWaitOutcome> WaitForReplicaAsync(ReadPosition position, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(position);
            lock (Waits)
            {
                Waits.Add(position.Value);
            }

            return Task.FromResult(_outcome);
        }
    }
}

/// <summary>The real port on SQLite (dev and tests without PostgreSQL): there is no position, so no header.</summary>
public sealed class ReadConsistencyWithoutPostgresApiTests(WalletAPIFactory factory) : IClassFixture<WalletAPIFactory>
{
    [Fact]
    public async Task Without_postgres_a_write_carries_no_position_and_a_read_after_one_still_answers()
    {
        Guid walletId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            walletId = (await scope.ServiceProvider.GetRequiredService<IMediator>()
                .Send(new OpenWalletCommand(Guid.NewGuid(), DateTime.UtcNow))).Value;
        }

        using var client = factory.CreateClient();
        using var write = new HttpRequestMessage(HttpMethod.Post, new Uri($"/api/wallets/{walletId}/top-ups", UriKind.Relative))
        {
            Content = JsonContent.Create(new { amount = 100 }),
        };
        write.Headers.Add("Idempotency-Key", "no-postgres");
        using var written = await client.SendAsync(write);
        using var read = new HttpRequestMessage(HttpMethod.Get, new Uri($"/api/wallets/{walletId}", UriKind.Relative));
        read.Headers.Add("X-Read-After", "0/16B3748");
        using var answered = await client.SendAsync(read);

        Assert.Equal(HttpStatusCode.Accepted, written.StatusCode);
        Assert.False(written.Headers.Contains("X-Read-After"));
        Assert.Equal(HttpStatusCode.OK, answered.StatusCode);
    }
}
