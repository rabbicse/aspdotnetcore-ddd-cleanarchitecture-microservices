using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Wallet.Application.Abstractions.Identity;

namespace Wallet.Infrastructure.Authentication;

/// <summary>
/// Bearer-token authentication against Chabi (https://github.com/rabbicse/chabi), the platform's identity provider.
/// Tokens are verified locally: signature against Chabi's JWKS, pinned algorithm, issuer, audience, lifetime and
/// <c>token_use=access</c>. With <c>Auth:Enabled=true</c> every endpoint requires an authenticated caller unless it
/// allows anonymous access (the health checks do).
/// </summary>
public static class AuthenticationExtensions
{
    /// <summary>Chabi's default access-token algorithm (<c>CHABI_ACCESS_TOKEN_ALG</c>).</summary>
    public const string DefaultAlgorithm = SecurityAlgorithms.RsaSha512;

    public const string JwksHttpClientName = "chabi-jwks";

    /// <summary>Operator permission: read every wallet, its ledger, transfers and withdrawals.</summary>
    public const string ReadPermission = "wallet:read";

    /// <summary>Operator permission: everything <see cref="ReadPermission"/> allows, and top up, transfer from and withdraw from every wallet.</summary>
    public const string OperatePermission = "wallet:operate";

    /// <summary>The permissions that are also authorization policies of the same name (the token's <c>permissions</c> claim).</summary>
    public static readonly IReadOnlyList<string> Permissions = [ReadPermission, OperatePermission];

    /// <summary>
    /// Registers authentication and authorization, and <see cref="ICurrentCaller"/> as the request's caller (for the
    /// application's ownership checks). With <c>Auth:Enabled=false</c> every endpoint is anonymous and every caller has
    /// full access.
    /// </summary>
    public static TBuilder AddAuth<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);

        var options = builder.Configuration.GetSection(AuthOptions.SectionName).Get<AuthOptions>() ?? new AuthOptions();

        builder.Services.AddHttpContextAccessor();
        var authEnabled = options.Enabled;
        builder.Services.Replace(ServiceDescriptor.Scoped<ICurrentCaller>(
            provider => new HttpCurrentCaller(provider.GetRequiredService<IHttpContextAccessor>(), authEnabled)));

        // Always registered, so the pipeline's UseAuthentication/UseAuthorization work in both modes.
        var authorization = builder.Services.AddAuthorizationBuilder();
        if (!options.Enabled)
        {
            // The permission policies exist (an endpoint may name them) but allow everyone.
            foreach (var permission in Permissions)
            {
                authorization.AddPolicy(permission, policy => policy.RequireAssertion(_ => true));
            }

            builder.Services.AddAuthentication();
            return builder;
        }

        var (issuer, jwksUrl) = Validate(options);
        var algorithms = options.Algorithms.Length > 0 ? options.Algorithms : [DefaultAlgorithm];

        builder.Services.AddHttpClient(JwksHttpClientName, client => client.Timeout = TimeSpan.FromSeconds(10));
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IHttpClientFactory>((bearer, httpClients) =>
            {
                // Keep Chabi's claim names (sub, roles, permissions) instead of the long XML-style ones.
                bearer.MapInboundClaims = false;

                // Not options.Authority: that would read the discovery document from the issuer URL, which a container
                // cannot always reach. The JWKS is read from the authority directly, cached, and read again when a
                // token names an unknown kid (key rotation), at most every 30 seconds.
                bearer.ConfigurationManager = new ConfigurationManager<OpenIdConnectConfiguration>(
                    jwksUrl,
                    new JwksRetriever(issuer),
                    new HttpDocumentRetriever(httpClients.CreateClient(JwksHttpClientName))
                    {
                        RequireHttps = options.RequireHttpsMetadata,
                    })
                {
                    RefreshInterval = TimeSpan.FromSeconds(30),
                };
                bearer.RefreshOnIssuerKeyNotFound = true;

                bearer.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidAlgorithms = algorithms,
                    RequireSignedTokens = true,
                    ValidateIssuerSigningKey = true,
                    ValidateIssuer = true,
                    ValidIssuer = issuer,
                    ValidateAudience = true,
                    ValidAudiences = options.Audiences,
                    ValidateLifetime = true,
                    RequireExpirationTime = true,
                    ClockSkew = options.ClockSkew,
                    NameClaimType = "sub",
                    RoleClaimType = "roles",
                };

                bearer.Events = new JwtBearerEvents
                {
                    // An OpenID Connect ID token has the same issuer, audience and keys; only token_use tells them apart.
                    OnTokenValidated = context =>
                    {
                        if (context.Principal?.FindFirst("token_use")?.Value != "access")
                        {
                            context.Fail("The token is not an access token.");
                        }

                        return Task.CompletedTask;
                    },
                };
            });

        authorization.SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
        foreach (var permission in Permissions)
        {
            authorization.AddPolicy(
                permission, policy => policy.RequireAuthenticatedUser().RequireClaim("permissions", permission));
        }

        return builder;
    }

    private static (string Issuer, string JwksUrl) Validate(AuthOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.Authority)
            || !Uri.TryCreate(options.Authority, UriKind.Absolute, out var authority))
        {
            throw new InvalidOperationException(
                "Auth:Authority must be Chabi's absolute base URL (or set Auth:Enabled=false). See docs/identity.md.");
        }

        if (options.RequireHttpsMetadata && authority.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException(
                $"Auth:Authority '{options.Authority}' is not https. Set Auth:RequireHttpsMetadata=false for a local stack only.");
        }

        if (options.Audiences.Length == 0 || options.Audiences.Any(string.IsNullOrWhiteSpace))
        {
            throw new InvalidOperationException(
                "Auth:Audiences must list the client_id of every Chabi application whose tokens this API accepts.");
        }

        var issuer = string.IsNullOrWhiteSpace(options.Issuer) ? options.Authority.TrimEnd('/') : options.Issuer;
        return (issuer, options.Authority.TrimEnd('/') + "/.well-known/jwks.json");
    }

    /// <summary>Builds the handler's configuration from Chabi's JWKS alone (no discovery document).</summary>
    private sealed class JwksRetriever(string issuer) : IConfigurationRetriever<OpenIdConnectConfiguration>
    {
        public async Task<OpenIdConnectConfiguration> GetConfigurationAsync(
            string address, IDocumentRetriever retriever, CancellationToken cancel)
        {
            var keys = new JsonWebKeySet(await retriever.GetDocumentAsync(address, cancel).ConfigureAwait(false));
            var configuration = new OpenIdConnectConfiguration { Issuer = issuer, JwksUri = address, JsonWebKeySet = keys };
            foreach (var key in keys.GetSigningKeys())
            {
                configuration.SigningKeys.Add(key);
            }

            return configuration;
        }
    }
}
