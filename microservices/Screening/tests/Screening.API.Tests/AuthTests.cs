using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Screening.API.Tests;

/// <summary>In <c>Testing</c> (auth off) every endpoint is anonymous; the other tests switch Chabi auth on.</summary>
public class AuthDisabledTests(ScreeningAPIFactory factory) : IClassFixture<ScreeningAPIFactory>
{
    [Fact]
    public async Task An_anonymous_request_is_allowed_when_auth_is_off()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/api/me", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}

/// <summary>
/// Chabi auth switched on, with a local RSA key standing in for Chabi's JWKS: the same checks run as in production
/// (pinned algorithm, signature, issuer, audience, lifetime, token_use).
/// </summary>
public class AuthEnabledTests(AuthEnabledTests.Factory factory) : IClassFixture<AuthEnabledTests.Factory>
{
    private const string Issuer = "https://id.example.test";
    private const string Audience = "app_screening_test";
    private static readonly string[] Roles = ["operator"];
    private static readonly string[] Permissions = ["screening:read"];

    [Fact]
    public async Task A_request_without_a_token_is_rejected()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/api/me", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains(response.Headers.WwwAuthenticate, header => header.Scheme == "Bearer");
    }

    [Fact]
    public async Task A_valid_access_token_is_accepted()
    {
        using var client = ClientWith(factory.Token(Audience));

        using var response = await client.GetAsync(new Uri("/api/me", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var me = await response.Content.ReadFromJsonAsync<MeBody>();
        Assert.NotNull(me);
        Assert.True(me.Authenticated);
        Assert.Equal("user-1", me.Subject);
        Assert.Equal(Roles, me.Roles);
        Assert.Equal(Permissions, me.Permissions);
    }

    [Fact]
    public async Task A_token_for_another_application_is_rejected()
    {
        using var client = ClientWith(factory.Token("app_someone_else"));

        using var response = await client.GetAsync(new Uri("/api/me", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task An_id_token_is_rejected()
    {
        using var client = ClientWith(factory.Token(Audience, tokenUse: "id"));

        using var response = await client.GetAsync(new Uri("/api/me", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task An_expired_token_is_rejected()
    {
        using var client = ClientWith(factory.Token(Audience, expires: DateTime.UtcNow.AddMinutes(-1)));

        using var response = await client.GetAsync(new Uri("/api/me", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Reading_screenings_needs_the_screening_read_permission()
    {
        var path = new Uri($"/api/screenings/{Guid.NewGuid()}", UriKind.Relative);

        using (var client = ClientWith(factory.Token(Audience)))
        using (var response = await client.GetAsync(path))
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode); // allowed; there is no such check
        }

        using (var client = ClientWith(factory.Token(Audience, permissions: ["wallet:read"])))
        using (var response = await client.GetAsync(path))
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        using (var client = factory.CreateClient())
        using (var response = await client.GetAsync(path))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    [Fact]
    public async Task Keeping_the_sanctions_list_needs_the_screening_admin_permission()
    {
        var path = new Uri("/api/sanctions", UriKind.Relative);

        using (var client = ClientWith(factory.Token(Audience)))
        using (var response = await client.GetAsync(path))
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode); // screening:read is not enough
        }

        using (var client = ClientWith(factory.Token(Audience, permissions: ["screening:admin"])))
        using (var response = await client.GetAsync(path))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    [Theory]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    public async Task Health_endpoints_stay_anonymous(string path)
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri(path, UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private HttpClient ClientWith(string token)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private sealed record MeBody(bool Authenticated, string? Subject, string[] Roles, string[] Permissions);

    public sealed class Factory : ScreeningAPIFactory
    {
        private readonly RSA _rsa = RSA.Create(2048);
        private readonly RsaSecurityKey _key;

        public Factory() => _key = new RsaSecurityKey(_rsa) { KeyId = "test-key" };

        public string Token(string audience, string tokenUse = "access", DateTime? expires = null, string[]? permissions = null)
        {
            var expiresAt = expires ?? DateTime.UtcNow.AddMinutes(15);
            return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = Issuer,
                Audience = audience,
                IssuedAt = expiresAt.AddMinutes(-15),
                NotBefore = expiresAt.AddMinutes(-15),
                Expires = expiresAt,
                SigningCredentials = new SigningCredentials(_key, SecurityAlgorithms.RsaSha512),
                Claims = new Dictionary<string, object>
                {
                    ["sub"] = "user-1",
                    ["client_id"] = audience,
                    ["token_use"] = tokenUse,
                    ["roles"] = Roles,
                    ["permissions"] = permissions ?? Permissions,
                },
            });
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Auth:Enabled", "true");
            builder.UseSetting("Auth:Authority", "https://chabi.example.test");
            builder.UseSetting("Auth:Issuer", Issuer);
            builder.UseSetting("Auth:Audiences:0", Audience);
            builder.ConfigureServices(services =>
                services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
                {
                    // Chabi's JWKS, without the network.
                    var configuration = new OpenIdConnectConfiguration { Issuer = Issuer };
                    configuration.SigningKeys.Add(_key);
                    options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
                }));
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                _rsa.Dispose();
            }
        }
    }
}
