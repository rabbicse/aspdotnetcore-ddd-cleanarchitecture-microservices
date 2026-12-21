using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Gateway.API.Tests;

/// <summary>Auth off (the default in Testing, Development and Docker): a request without a token is forwarded.</summary>
public class EdgeAuthDisabledTests(GatewayFixture gateway) : IClassFixture<GatewayFixture>
{
    [Fact]
    public async Task A_request_without_a_token_is_forwarded()
    {
        using var client = gateway.CreateClient();

        using var response = await client.GetAsync(new Uri("/wallet/api/wallets/me", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Operator_routes_are_open_too()
    {
        using var client = gateway.CreateClient();

        using var response = await client.GetAsync(new Uri("/screening/api/screenings", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}

/// <summary>
/// Edge auth on, with a local RSA key standing in for Chabi's JWKS: the same checks as the services (pinned algorithm,
/// signature, issuer, audience, lifetime, token_use). The token itself is forwarded unchanged.
/// </summary>
public class EdgeAuthEnabledTests(EdgeAuthEnabledTests.Fixture gateway) : IClassFixture<EdgeAuthEnabledTests.Fixture>
{
    internal const string Issuer = "https://id.example.test";
    internal const string Audience = "app_wallet_test";

    [Fact]
    public async Task A_request_without_a_token_is_401_and_never_forwarded()
    {
        using var client = gateway.CreateClient();
        var before = gateway.Wallet.Requests.Count;

        using var response = await client.GetAsync(new Uri("/wallet/api/wallets/me", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains(response.Headers.WwwAuthenticate, header => header.Scheme == "Bearer");
        Assert.Equal(before, gateway.Wallet.Requests.Count);
    }

    [Fact]
    public async Task A_valid_access_token_is_forwarded_unchanged()
    {
        var token = gateway.Token(Audience, subject: "user-ok");
        using var client = ClientWith(token);

        using var response = await client.GetAsync(new Uri("/wallet/api/wallets/me", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Bearer " + token, gateway.Wallet.LastRequest.Headers["Authorization"]);
    }

    [Theory]
    [InlineData("app_someone_else", "access", 15)]
    [InlineData(Audience, "id", 15)]
    [InlineData(Audience, "access", -1)]
    public async Task A_wrong_audience_an_id_token_or_an_expired_token_is_401(string audience, string tokenUse, int minutes)
    {
        using var client = ClientWith(gateway.Token(audience, tokenUse, DateTime.UtcNow.AddMinutes(minutes), "user-bad"));

        using var response = await client.GetAsync(new Uri("/kyc/api/customers/me", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task The_realtime_route_is_anonymous_at_the_edge()
    {
        using var client = gateway.CreateClient();

        using var response = await client.GetAsync(new Uri("/realtime/info", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task An_operator_route_is_403_without_the_operator_role_and_never_forwarded()
    {
        using var client = ClientWith(gateway.Token(Audience, subject: "user-customer"));
        var before = gateway.Screening.Requests.Count;

        using var response = await client.GetAsync(new Uri("/screening/api/screenings", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(before, gateway.Screening.Requests.Count);
    }

    [Fact]
    public async Task An_operator_token_reaches_the_back_office()
    {
        using var client = ClientWith(gateway.Token(Audience, subject: "user-operator", roles: ["operator"]));

        using var response = await client.GetAsync(new Uri("/screening/api/screenings", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("/api/screenings", gateway.Screening.LastRequest.Path);
    }

    [Fact]
    public async Task A_customer_route_needs_no_role()
    {
        using var client = ClientWith(gateway.Token(Audience, subject: "user-customer-2"));

        using var response = await client.GetAsync(new Uri("/wallet/api/wallets/me", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    public async Task Health_endpoints_stay_anonymous(string path)
    {
        using var client = gateway.CreateClient();

        using var response = await client.GetAsync(new Uri(path, UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private HttpClient ClientWith(string token)
    {
        var client = gateway.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    public class Fixture : GatewayFixture, IDisposable
    {
        private readonly RSA _rsa = RSA.Create(2048);
        private readonly RsaSecurityKey _key;

        public Fixture() => _key = new RsaSecurityKey(_rsa) { KeyId = "test-key" };

        /// <summary>A Chabi-like access token.</summary>
        public string Token(string audience, string tokenUse = "access", DateTime? expires = null, string subject = "user-1", string[]? roles = null)
        {
            var expiresAt = expires ?? DateTime.UtcNow.AddMinutes(15);
            var claims = new Dictionary<string, object>
            {
                ["sub"] = subject,
                ["client_id"] = audience,
                ["token_use"] = tokenUse,
            };
            if (roles is not null)
            {
                claims["roles"] = roles;
            }

            return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = Issuer,
                Audience = audience,
                IssuedAt = expiresAt.AddMinutes(-15),
                NotBefore = expiresAt.AddMinutes(-15),
                Expires = expiresAt,
                SigningCredentials = new SigningCredentials(_key, SecurityAlgorithms.RsaSha512),
                Claims = claims,
            });
        }

        protected override void Configure(IDictionary<string, string?> settings)
        {
            settings["Auth:Enabled"] = "true";
            settings["Auth:Authority"] = "https://chabi.example.test";
            settings["Auth:Issuer"] = Issuer;
            settings["Auth:Audiences:0"] = Audience;
        }

        protected override Factory CreateFactory(IReadOnlyDictionary<string, string?> settings) => new KeyedFactory(settings, _key);

        public void Dispose()
        {
            _rsa.Dispose();
            GC.SuppressFinalize(this);
        }

        private sealed class KeyedFactory(IReadOnlyDictionary<string, string?> settings, SecurityKey key) : Factory(settings)
        {
            protected override void ConfigureWebHost(IWebHostBuilder builder)
            {
                base.ConfigureWebHost(builder);
                builder.ConfigureServices(services =>
                    services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
                    {
                        // Chabi's JWKS, without the network.
                        var configuration = new OpenIdConnectConfiguration { Issuer = Issuer };
                        configuration.SigningKeys.Add(key);
                        options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
                    }));
            }
        }
    }
}

/// <summary>With edge auth on, the rate limiter partitions by the verified token's subject.</summary>
public class EdgeAuthRateLimitTests(EdgeAuthRateLimitTests.Fixture gateway) : IClassFixture<EdgeAuthRateLimitTests.Fixture>
{
    private const string Audience = EdgeAuthEnabledTests.Audience;

    [Fact]
    public async Task Rate_limits_are_per_verified_subject()
    {
        using var alice = ClientWith(gateway.Token(Audience, subject: "user-alice"));
        using var bob = ClientWith(gateway.Token(Audience, subject: "user-bob"));

        using var aliceFirst = await alice.GetAsync(new Uri("/kyc/api/customers/me", UriKind.Relative));
        using var aliceSecond = await alice.GetAsync(new Uri("/kyc/api/customers/me", UriKind.Relative));
        using var bobFirst = await bob.GetAsync(new Uri("/kyc/api/customers/me", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, aliceFirst.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, aliceSecond.StatusCode);
        Assert.Equal(HttpStatusCode.OK, bobFirst.StatusCode);
    }

    private HttpClient ClientWith(string token)
    {
        var client = gateway.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    public sealed class Fixture : EdgeAuthEnabledTests.Fixture
    {
        protected override void Configure(IDictionary<string, string?> settings)
        {
            base.Configure(settings);
            // One request per subject.
            settings["RateLimiting:TokenLimit"] = "1";
            settings["RateLimiting:TokensPerPeriod"] = "1";
            settings["RateLimiting:ReplenishmentPeriod"] = "01:00:00";
        }
    }
}
