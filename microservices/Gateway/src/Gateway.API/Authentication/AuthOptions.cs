namespace Gateway.API.Authentication;

/// <summary>
/// How the gateway verifies Chabi access tokens (configuration section <c>Auth</c>). See <c>docs/identity.md</c>.
/// </summary>
public sealed class AuthOptions
{
    public const string SectionName = "Auth";

    /// <summary>Requires a valid bearer token on every route except the health checks and routes marked <c>Anonymous</c>. Off in <c>Development</c>, <c>Docker</c> and <c>Testing</c>; the services verify tokens themselves in any case.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Chabi's base URL as the gateway reaches it (in compose <c>http://chabi:8080</c>). The signing keys are read from
    /// <c>{Authority}/.well-known/jwks.json</c>.
    /// </summary>
    public string? Authority { get; set; }

    /// <summary>
    /// The <c>iss</c> claim: Chabi's <c>CHABI_ISSUER</c>, its public URL. Defaults to <see cref="Authority"/>; set it when
    /// the service reaches Chabi at another address (a container network) than the public one.
    /// </summary>
    public string? Issuer { get; set; }

    /// <summary>Accepted <c>aud</c> values: the <c>client_id</c>s of the Chabi applications whose tokens the gateway lets through.</summary>
    public string[] Audiences { get; set; } = [];

    /// <summary>Accepted signing algorithms, pinned (never taken from the token). Empty means <c>RS512</c>, Chabi's default.</summary>
    public string[] Algorithms { get; set; } = [];

    /// <summary>Tolerance for <c>exp</c> and <c>nbf</c>. Chabi tokens live 15 minutes; the 5-minute default would add a third.</summary>
    public TimeSpan ClockSkew { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Refuses an <c>http://</c> authority. Only a local stack (compose, a developer machine) turns it off.</summary>
    public bool RequireHttpsMetadata { get; set; } = true;
}
