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
