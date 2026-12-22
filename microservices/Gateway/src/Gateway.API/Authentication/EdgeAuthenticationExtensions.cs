using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Gateway.API.Authentication;

/// <summary>
/// Optional token check at the edge, the same Chabi verification the services run (Wallet's
/// <c>AuthenticationExtensions</c>): signature against Chabi's JWKS, pinned algorithm, issuer, audience, lifetime and
/// <c>token_use=access</c>. It is defence in depth, not the only check: the gateway forwards the <c>Authorization</c>
/// header unchanged and every service verifies the token again and decides permissions and ownership itself. With
/// <c>Auth:Enabled=true</c> a route needs an authenticated caller unless its <c>AuthorizationPolicy</c> is
/// <c>Anonymous</c> (the realtime route: browsers cannot send headers on a WebSocket, the push service checks its own
/// handshake). The gateway's own health endpoints stay anonymous.
/// </summary>
public static class EdgeAuthenticationExtensions
{
    /// <summary>Chabi's default access-token algorithm (<c>CHABI_ACCESS_TOKEN_ALG</c>).</summary>
    public const string DefaultAlgorithm = SecurityAlgorithms.RsaSha512;

    public const string JwksHttpClientName = "chabi-jwks";

    /// <summary>
    /// Route policy for the back-office routes (screening, payout, analytics, accounting): a verified token with Chabi's
    /// <c>operator</c> role. With <c>Auth:Enabled=false</c> it allows everyone, like every other route.
    /// </summary>
    public const string OperatorPolicy = "operator";

    public const string OperatorRole = "operator";

    /// <summary>Registers authentication and authorization. With <c>Auth:Enabled=false</c> every route is anonymous.</summary>
    public static TBuilder AddEdgeAuthentication<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);

        var options = builder.Configuration.GetSection(AuthOptions.SectionName).Get<AuthOptions>() ?? new AuthOptions();

        // Always registered, so UseAuthentication/UseAuthorization work in both modes.
        var authorization = builder.Services.AddAuthorizationBuilder();
        if (!options.Enabled)
        {
            // Registered anyway: YARP refuses a route whose AuthorizationPolicy does not exist.
            authorization.AddPolicy(OperatorPolicy, policy => policy.RequireAssertion(_ => true));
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
                // Keep Chabi's claim names (sub, roles, permissions); the rate limiter partitions by sub.
                bearer.MapInboundClaims = false;

                // The JWKS is read from the authority directly (not the discovery document at the issuer URL, which a
                // container cannot always reach), cached, and read again on an unknown kid at most every 30 seconds.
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

        // Routes without an AuthorizationPolicy (every API route) need an authenticated caller; the back office an operator
        // (the token's "roles" claim, RoleClaimType above). Finer permissions and ownership stay with the services.
        authorization.SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
        authorization.AddPolicy(OperatorPolicy, policy => policy.RequireAuthenticatedUser().RequireRole(OperatorRole));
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
                "Auth:Audiences must list the client_id of every Chabi application whose tokens the gateway lets through.");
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
