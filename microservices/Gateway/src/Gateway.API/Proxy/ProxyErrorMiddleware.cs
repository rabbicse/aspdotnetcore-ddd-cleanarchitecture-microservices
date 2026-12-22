using Microsoft.AspNetCore.Http.Timeouts;
using Yarp.ReverseProxy.Forwarder;
using Yarp.ReverseProxy.Model;

namespace Gateway.API.Proxy;

/// <summary>
/// Runs in YARP's proxy pipeline. When forwarding failed before the response started (the service is not running,
/// refused the connection, has no healthy replica, or the route's request timeout fired), YARP has only set the status
/// code; this adds an RFC 9457 problem body naming the service, like the services' own errors, and logs the failure:
/// <c>502</c> (unreachable), <c>503</c> (no available destination), <c>504</c> (timed out).
/// </summary>
public sealed partial class ProxyErrorMiddleware(RequestDelegate next, ILogger<ProxyErrorMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        await next(context).ConfigureAwait(false);

        var error = context.GetForwarderErrorFeature();
        if (error is null || context.Response.HasStarted)
        {
            return;
        }

        // The route's timeout cancelled the forwarded call: YARP reports a cancelled request (400); the client is owed a 504.
        if (TimedOut(context))
        {
            context.Response.StatusCode = StatusCodes.Status504GatewayTimeout;
        }

        if (context.Response.StatusCode < 500)
        {
            return;
        }

        var cluster = Cluster(context);
        LogForwardingFailed(logger, cluster, error.Error, context.Response.StatusCode, error.Exception);
        await WriteProblemAsync(context, context.Response.StatusCode, cluster).ConfigureAwait(false);
    }

    /// <summary>The request timeout policy's writer, when the cancellation surfaced as an exception instead.</summary>
    public static Task WriteTimeoutAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return WriteProblemAsync(context, StatusCodes.Status504GatewayTimeout, Cluster(context));
    }

    private static bool TimedOut(HttpContext context) =>
        context.Features.Get<IHttpRequestTimeoutFeature>() is { RequestTimeoutToken.IsCancellationRequested: true };

    private static string Cluster(HttpContext context) =>
        context.Features.Get<IReverseProxyFeature>()?.Route.Config.ClusterId ?? "unknown";

    private static async Task WriteProblemAsync(HttpContext context, int status, string cluster)
    {
        context.Response.StatusCode = status;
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
                Detail = status == StatusCodes.Status504GatewayTimeout
                    ? $"The '{cluster}' service did not answer in time."
                    : $"The '{cluster}' service could not be reached through the gateway.",
                Extensions = { ["service"] = cluster },
            },
        }).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Forwarding to cluster {Cluster} failed ({Error}); answered {StatusCode}")]
    private static partial void LogForwardingFailed(
        ILogger logger, string cluster, ForwarderError error, int statusCode, Exception? exception);
}
