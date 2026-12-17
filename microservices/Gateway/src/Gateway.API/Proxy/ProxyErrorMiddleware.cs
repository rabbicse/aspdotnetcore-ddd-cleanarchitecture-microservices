using Yarp.ReverseProxy.Forwarder;
using Yarp.ReverseProxy.Model;

namespace Gateway.API.Proxy;

/// <summary>
/// Runs in YARP's proxy pipeline. When forwarding failed before the response started (the service is not running,
/// refused the connection or timed out), YARP has only set the status code (<c>502</c>, <c>503</c>, <c>504</c>); this
/// adds an RFC 9457 problem body naming the service, like the services' own errors, and logs the failure.
/// </summary>
public sealed partial class ProxyErrorMiddleware(RequestDelegate next, ILogger<ProxyErrorMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        await next(context).ConfigureAwait(false);

        var error = context.GetForwarderErrorFeature();
        if (error is null || context.Response.HasStarted || context.Response.StatusCode < 500)
        {
            return;
        }

        var cluster = context.GetReverseProxyFeature().Route.Config.ClusterId ?? "unknown";
        LogForwardingFailed(logger, cluster, error.Error, context.Response.StatusCode, error.Exception);

        var status = context.Response.StatusCode;
        await context.RequestServices.GetRequiredService<IProblemDetailsService>().TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            ProblemDetails =
            {
                Status = status,
                Title = status switch
                {
                    StatusCodes.Status504GatewayTimeout => "Gateway timeout",
                    StatusCodes.Status503ServiceUnavailable => "Service unavailable",
                    _ => "Bad gateway",
                },
                Detail = $"The '{cluster}' service could not be reached through the gateway.",
                Extensions = { ["service"] = cluster },
            },
        }).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Forwarding to cluster {Cluster} failed ({Error}); answered {StatusCode}")]
    private static partial void LogForwardingFailed(
        ILogger logger, string cluster, ForwarderError error, int statusCode, Exception? exception);
}
