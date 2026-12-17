using Gateway.API.Edge;
using Gateway.API.Proxy;
using Microsoft.Extensions.Primitives;

namespace Gateway.API.Tests;

public class LocationRewriteTests
{
    private static readonly Uri Destination = new("http://wallet-api:8080/api/wallets/w-1/top-ups");

    [Theory]
    [InlineData("/api/wallets/w-1", "/wallet/api/wallets/w-1")]
    [InlineData("http://wallet-api:8080/api/transfers/9?x=1", "/wallet/api/transfers/9?x=1")]
    [InlineData("HTTP://WALLET-API:8080/api/transfers/9", "/wallet/api/transfers/9")]
    public void A_location_on_the_service_goes_back_through_the_prefix(string location, string expected) =>
        Assert.Equal(expected, LocationRewriteTransformProvider.Rewrite(location, Destination, "/wallet"));

    [Theory]
    [InlineData("")]
    [InlineData("https://bank.example.test/pay")]
    [InlineData("http://wallet-api:9999/api/x")]
    [InlineData("//cdn.example.test/x")]
    [InlineData("things/1")]
    public void Any_other_location_is_left_alone(string location) =>
        Assert.Null(LocationRewriteTransformProvider.Rewrite(location, Destination, "/wallet"));
}

public class CorrelationIdTests
{
    [Theory]
    [InlineData("abc-123")]
    [InlineData("0af7651916cd43dd8448eb211c80319c")]
    [InlineData("svc:req_1.2")]
    public void A_safe_id_is_kept(string id) => Assert.Equal(id, CorrelationIdMiddleware.Accept(new StringValues(id)));

    [Theory]
    [InlineData("has space")]
    [InlineData("new\nline")]
    [InlineData("<script>")]
    public void An_unsafe_id_is_refused(string id) => Assert.Null(CorrelationIdMiddleware.Accept(new StringValues(id)));

    [Fact]
    public void An_oversized_or_repeated_id_is_refused()
    {
        Assert.Null(CorrelationIdMiddleware.Accept(new StringValues(new string('a', CorrelationIdMiddleware.MaxLength + 1))));
        Assert.Null(CorrelationIdMiddleware.Accept(new StringValues(["a", "b"])));
        Assert.Null(CorrelationIdMiddleware.Accept(StringValues.Empty));
    }
}
