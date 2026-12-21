namespace Gateway.API.Edge;

/// <summary>Who a request counts against.</summary>
public static class ClientIdentity
{
    /// <summary>
    /// The rate-limit partition: the verified token's <c>sub</c> when the gateway checks tokens, else the client address
    /// (the real one behind trusted proxies, see <see cref="TrustedForwardedHeadersMiddleware"/>). An unverified token is
    /// never trusted for this (anyone could mint a new <c>sub</c> per request).
    /// </summary>
    public static string Key(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.User.Identity?.IsAuthenticated == true && context.User.FindFirst("sub")?.Value is { Length: > 0 } sub)
        {
            return "sub:" + sub;
        }

        return "ip:" + Address(context);
    }

    /// <summary>The client address as text, IPv4-mapped IPv6 written as IPv4.</summary>
    public static string Address(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Connection.RemoteIpAddress is { } address ? TrustedProxySet.Normalize(address).ToString() : "unknown";
    }

    public static bool IsGatewayHealth(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase);
    }
}
