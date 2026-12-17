using Yarp.ReverseProxy.Transforms;
using Yarp.ReverseProxy.Transforms.Builder;

namespace Gateway.API.Proxy;

/// <summary>
/// For every route that strips a prefix (<c>PathRemovePrefix</c>): sends the prefix to the service as
/// <c>X-Forwarded-Prefix</c> (YARP's default forwarders would derive it from the gateway's empty path base and drop it),
/// and puts the prefix back into the <c>Location</c>
/// header of the service's response, so a client that follows it stays on the gateway: <c>/api/wallets/7</c> becomes
/// <c>/wallet/api/wallets/7</c>, and an absolute URL on the service's own address
/// (<c>http://wallet-api:8080/api/transfers/9</c>, as <c>CreatedAtAction</c> writes it) becomes the same relative path.
/// Any other <c>Location</c> (another host, a relative reference without a leading slash) is left alone.
/// </summary>
public sealed class LocationRewriteTransformProvider : ITransformProvider
{
    public const string PathRemovePrefixKey = "PathRemovePrefix";

    public const string ForwardedPrefixHeader = "X-Forwarded-Prefix";

    public void ValidateRoute(TransformRouteValidationContext context)
    {
    }

    public void ValidateCluster(TransformClusterValidationContext context)
    {
    }

    public void Apply(TransformBuilderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var prefix = context.Route.Transforms?
            .Select(transform => transform.TryGetValue(PathRemovePrefixKey, out var value) ? value : null)
            .FirstOrDefault(value => !string.IsNullOrEmpty(value));
        if (prefix is null)
        {
            return;
        }

        // The default X-Forwarded-For/-Proto/-Host (Set: a client's own values are replaced), with the prefix set here.
        var forwardedPrefix = prefix;
        context.UseDefaultForwarders = false;
        context.AddXForwardedFor("X-Forwarded-For", ForwardedTransformActions.Set);
        context.AddXForwardedProto("X-Forwarded-Proto", ForwardedTransformActions.Set);
        context.AddXForwardedHost("X-Forwarded-Host", ForwardedTransformActions.Set);
        context.AddRequestHeaderRemove("Forwarded");
        context.AddRequestTransform(transform =>
        {
            transform.ProxyRequest.Headers.Remove(ForwardedPrefixHeader);
            transform.ProxyRequest.Headers.TryAddWithoutValidation(
                ForwardedPrefixHeader, transform.HttpContext.Request.PathBase + forwardedPrefix);
            return ValueTask.CompletedTask;
        });

        context.AddResponseTransform(transform =>
        {
            var headers = transform.HttpContext.Response.Headers;
            var rewritten = Rewrite(
                headers.Location.ToString(),
                transform.ProxyResponse?.RequestMessage?.RequestUri,
                transform.HttpContext.Request.PathBase + prefix);
            if (rewritten is not null)
            {
                headers.Location = rewritten;
            }

            return ValueTask.CompletedTask;
        });
    }

    /// <summary>The <c>Location</c> as the client should see it, or <c>null</c> to keep it as it is.</summary>
    public static string? Rewrite(string location, Uri? destination, string prefix)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        if (string.IsNullOrEmpty(location))
        {
            return null;
        }

        // Checked first: on Linux "/api/x" also parses as an absolute file:// URI.
        if (location.StartsWith('/'))
        {
            return location.StartsWith("//", StringComparison.Ordinal) ? null : prefix.TrimEnd('/') + location;
        }

        if (destination is not null
            && Uri.TryCreate(location, UriKind.Absolute, out var absolute)
            && string.Equals(absolute.Scheme, destination.Scheme, StringComparison.OrdinalIgnoreCase)
            && string.Equals(absolute.Authority, destination.Authority, StringComparison.OrdinalIgnoreCase))
        {
            return prefix.TrimEnd('/') + absolute.PathAndQuery + absolute.Fragment;
        }

        return null;
    }
}
