using System.Globalization;
using Microsoft.Extensions.Options;

namespace Gateway.API.Edge;

/// <summary>
/// Security headers on every response, the services' and the gateway's own: <c>X-Content-Type-Options: nosniff</c>,
/// <c>Referrer-Policy: no-referrer</c>, <c>Cache-Control: no-store</c> unless the service chose a caching policy, no
/// <c>Server</c> or <c>X-Powered-By</c> (Kestrel's own header is off too), and <c>Strict-Transport-Security</c> only
/// when the request came over TLS. Applied when the response starts, after the forwarder copied the service's headers.
/// </summary>
public sealed class SecurityHeadersMiddleware(RequestDelegate next, IOptions<SecurityHeadersOptions> options)
{
    private readonly SecurityHeadersOptions _options = options.Value;

    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (_options.Enabled)
        {
            context.Response.OnStarting(() =>
            {
                Apply(context);
                return Task.CompletedTask;
            });
        }

        return next(context);
    }

    private void Apply(HttpContext context)
    {
        var headers = context.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "no-referrer";
        if (string.IsNullOrEmpty(headers.CacheControl))
        {
            headers.CacheControl = "no-store";
        }

        headers.Remove("Server");
        headers.Remove("X-Powered-By");

        if (context.Request.IsHttps && _options.HstsMaxAge > TimeSpan.Zero)
        {
            headers.StrictTransportSecurity =
                "max-age=" + ((long)_options.HstsMaxAge.TotalSeconds).ToString(CultureInfo.InvariantCulture) + "; includeSubDomains";
        }
    }
}
