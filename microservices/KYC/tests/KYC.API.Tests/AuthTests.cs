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

namespace KYC.API.Tests;

/// <summary>In <c>Testing</c> (auth off) every endpoint is anonymous, the permission policies included.</summary>
public sealed class AuthDisabledTests(KycApiFactory factory) : IClassFixture<KycApiFactory>
{
    [Theory]
    [InlineData("/api/customers")]
    [InlineData("/api/customers/search?q=ada")]
    public async Task An_anonymous_request_is_allowed_when_auth_is_off(string path)
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri(path, UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}

/// <summary>
/// Chabi auth switched on, with a local RSA key standing in for Chabi's JWKS: the same checks run as in production
/// (pinned algorithm, signature, issuer, audience, lifetime, token_use), then the permission policies.
/// </summary>
public sealed class AuthEnabledTests(AuthEnabledTests.Factory factory) : IClassFixture<AuthEnabledTests.Factory>
{
    private const string Issuer = "https://id.example.test";
    private const string Audience = "app_wallet_test";

    [Fact]
    public async Task A_request_without_a_token_is_rejected()
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri($"/api/customers/{Guid.NewGuid()}", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains(response.Headers.WwwAuthenticate, header => header.Scheme == "Bearer");
    }

    [Fact]
    public async Task A_valid_token_passes_the_fallback_policy()
    {
        using var client = ClientWith(factory.Token());

        using var response = await client.GetAsync(new Uri($"/api/customers/{Guid.NewGuid()}", UriKind.Relative));

        // No such customer: the request got past authentication.
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task A_token_for_another_application_is_rejected()
    {
        using var client = ClientWith(factory.Token(audience: "app_someone_else"));

        using var response = await client.GetAsync(new Uri($"/api/customers/{Guid.NewGuid()}", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task An_id_token_is_rejected()
    {
        using var client = ClientWith(factory.Token(tokenUse: "id"));

        using var response = await client.GetAsync(new Uri($"/api/customers/{Guid.NewGuid()}", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Listing_customers_without_kyc_read_is_forbidden()
    {
        using var client = ClientWith(factory.Token());

        using var response = await client.GetAsync(new Uri("/api/customers", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Listing_customers_with_kyc_read_is_allowed()
    {
        using var client = ClientWith(factory.Token(permissions: ["kyc:read"]));

        using var response = await client.GetAsync(new Uri("/api/customers", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Verifying_without_kyc_review_is_forbidden()
    {
        using var client = ClientWith(factory.Token(permissions: ["kyc:read"]));

        using var response = await client.PostAsync(
            new Uri($"/api/customers/{Guid.NewGuid()}/verify", UriKind.Relative), content: null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Verifying_with_kyc_review_is_authorized()
    {
        using var client = ClientWith(factory.Token(permissions: ["kyc:review"]));

        using var response = await client.PostAsync(
            new Uri($"/api/customers/{Guid.NewGuid()}/verify", UriKind.Relative), content: null);

        Assert.NotEqual(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.NotEqual(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task A_document_download_url_of_an_unknown_customer_is_not_found_for_a_customer_token()
    {
        // No longer an operator-only endpoint: the owner may download their own documents (see OwnershipTests).
        using var client = ClientWith(factory.Token());

        using var response = await client.GetAsync(
            new Uri($"/api/customers/{Guid.NewGuid()}/documents/{Guid.NewGuid()}/download-url", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Starting_a_document_upload_needs_only_an_authenticated_caller()
    {
        using var client = ClientWith(factory.Token());

        using var response = await client.PostAsJsonAsync(
            new Uri($"/api/customers/{Guid.NewGuid()}/documents", UriKind.Relative),
            new { kind = "Selfie", contentType = "image/jpeg", size = 1024 });

        Assert.NotEqual(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.NotEqual(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    [InlineData("/openapi/v1.json")]
    public async Task Health_and_openapi_stay_anonymous(string path)
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri(path, UriKind.Relative));

        // /health/ready may be 503 here (Testing has no databases); it must not ask for a token.
        Assert.NotEqual(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.NotEqual(HttpStatusCode.Forbidden, response.StatusCode);
    }

    private HttpClient ClientWith(string token)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    public sealed class Factory : KycApiFactory
    {
        private readonly RSA _rsa = RSA.Create(2048);
        private readonly RsaSecurityKey _key;

        public Factory() => _key = new RsaSecurityKey(_rsa) { KeyId = "test-key" };

        public string Token(
            string audience = Audience, string tokenUse = "access", string[]? permissions = null, string subject = "user-1")
        {
            var expiresAt = DateTime.UtcNow.AddMinutes(15);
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
                    ["sub"] = subject,
                    ["client_id"] = audience,
                    ["token_use"] = tokenUse,
                    ["permissions"] = permissions ?? [],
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
