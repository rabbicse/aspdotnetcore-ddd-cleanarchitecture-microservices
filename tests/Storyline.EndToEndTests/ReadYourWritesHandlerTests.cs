using System.Net;

namespace Storyline.EndToEndTests;

/// <summary>The client side of Wallet's read-your-writes (no stack needed).</summary>
public sealed class ReadYourWritesHandlerTests
{
    [Fact]
    public async Task A_get_carries_the_newest_position_any_write_answered()
    {
        var service = new Service();
        using var client = new HttpClient(new ReadYourWritesHandler(service)) { BaseAddress = new Uri("http://wallet/") };

        await SendAsync(client, HttpMethod.Get, answer: null);
        await SendAsync(client, HttpMethod.Post, answer: "0/FFFFFFF0");
        await SendAsync(client, HttpMethod.Get, answer: null);
        await SendAsync(client, HttpMethod.Post, answer: "1/10"); // past 0/FFFFFFF0: compared as numbers, not text
        await SendAsync(client, HttpMethod.Post, answer: "0/FFFFFFFF"); // older (another replica answered late): kept out
        await SendAsync(client, HttpMethod.Get, answer: null);

        Assert.Equal([null, null, "0/FFFFFFF0", null, null, "1/10"], service.Sent);
    }

    [Fact]
    public async Task A_get_carries_the_newest_position_of_every_shard_written_to()
    {
        var service = new Service();
        using var client = new HttpClient(new ReadYourWritesHandler(service)) { BaseAddress = new Uri("http://wallet/") };

        await SendAsync(client, HttpMethod.Post, answer: "wallet_02:0/20");
        await SendAsync(client, HttpMethod.Get, answer: null);
        await SendAsync(client, HttpMethod.Post, answer: "wallet:5/1"); // another shard's log: kept beside, never compared
        await SendAsync(client, HttpMethod.Post, answer: "wallet_02:0/10"); // older on its shard: kept out
        await SendAsync(client, HttpMethod.Post, answer: "wallet_02:0/30");
        await SendAsync(client, HttpMethod.Get, answer: null);

        Assert.Equal([null, "wallet_02:0/20", null, null, null, "wallet:5/1, wallet_02:0/30"], service.Sent);
    }

    [Theory]
    [InlineData("wallet:16/B374D848", "wallet", 0x16_B374D848UL)]
    [InlineData("wallet_02:0/1", "wallet_02", 1UL)]
    [InlineData("0/1", "", 1UL)]
    public void A_token_is_a_shard_and_a_position(string text, string shard, ulong value)
    {
        Assert.True(ReadYourWritesHandler.TryParseToken(text, out var parsedShard, out var parsed));
        Assert.Equal((shard, value), (parsedShard, parsed));
    }

    [Theory]
    [InlineData("16/B374D848", 0x16_B374D848UL)]
    [InlineData("0/0", 0UL)]
    [InlineData("FFFFFFFF/FFFFFFFF", ulong.MaxValue)]
    public void A_position_is_one_number(string text, ulong value)
    {
        Assert.True(ReadYourWritesHandler.TryParse(text, out var parsed));
        Assert.Equal(value, parsed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("16")]
    [InlineData("1/2/3")]
    [InlineData("G/1")]
    [InlineData("100000000/0")]
    public void Anything_else_is_not_a_position(string text) => Assert.False(ReadYourWritesHandler.TryParse(text, out _));

    private static async Task SendAsync(HttpClient client, HttpMethod method, string? answer)
    {
        using var request = new HttpRequestMessage(method, "api/x");
        if (answer is not null)
        {
            request.Options.Set(Service.Answer, answer);
        }

        using var response = await client.SendAsync(request);
    }

    /// <summary>Records the position each request carried and answers the one the test asked for.</summary>
    private sealed class Service : HttpMessageHandler
    {
        public static readonly HttpRequestOptionsKey<string> Answer = new("answer");

        public List<string?> Sent { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Sent.Add(request.Headers.TryGetValues(ReadYourWritesHandler.HeaderName, out var values) ? values.Single() : null);
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            if (request.Options.TryGetValue(Answer, out var answer))
            {
                response.Headers.Add(ReadYourWritesHandler.HeaderName, answer);
            }

            return Task.FromResult(response);
        }
    }
}
