using Gateway.API.Edge;
using Microsoft.Extensions.Options;
using Yarp.ReverseProxy.Forwarder;
using Yarp.ReverseProxy.Model;

namespace Gateway.API.Proxy;

/// <summary>Retrying on another replica (configuration section <c>Retries</c>).</summary>
public sealed class RetryOptions
{
    public const string SectionName = "Retries";

    public bool Enabled { get; set; } = true;

    /// <summary>Further attempts after the first, each on a destination not tried yet.</summary>
    public int MaxRetries { get; set; } = 1;

    /// <summary>
    /// How long the forwarder waits to open a connection to a destination. A replica that is gone (its container
    /// stopped, its address no longer answering) costs this much before the retry moves on; inside one network a
    /// connection opens in well under a millisecond.
    /// </summary>
    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(2);
}

/// <summary>
/// Runs in YARP's proxy pipeline, before load balancing. When forwarding failed before any response came back
/// (<see cref="ForwarderError.Request"/>: connection refused or reset; or the connection could not be opened within
/// <see cref="RetryOptions.ConnectTimeout"/>, the replica gone) it forwards the request once more
/// to another destination of the cluster, and only when that is safe: <c>GET</c> and <c>HEAD</c>, or a <c>POST</c> that
/// carries an <c>Idempotency-Key</c> (the service answers a repeat with the first result, docs/idempotency.md). A keyless
/// <c>POST</c>, any other method, a response timeout, a WebSocket and anything after the response started are never
/// retried.
/// The body of a retryable request is buffered (bounded by <c>Limits:MaxRequestBodySize</c>) so it can be sent again.
/// </summary>
public sealed partial class SafeRetryMiddleware(
    RequestDelegate next,
    IOptionsMonitor<RetryOptions> options,
    IOptions<RequestLimitsOptions> limits,
    ILogger<SafeRetryMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var settings = options.CurrentValue;
        var proxy = context.GetReverseProxyFeature();
        var candidates = proxy.AvailableDestinations;
        if (!settings.Enabled || settings.MaxRetries <= 0 || candidates.Count < 2 || !IsRetryable(context))
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
        {
            context.Request.EnableBuffering(bufferThreshold: 64 * 1024, bufferLimit: limits.Value.MaxRequestBodySize);
        }

        var tried = new HashSet<DestinationState>();
        for (var attempt = 0; ; attempt++)
        {
            await next(context).ConfigureAwait(false);

            var error = context.GetForwarderErrorFeature();
            if (error is null || !IsFailureBeforeSending(error) || context.Response.HasStarted
                || context.RequestAborted.IsCancellationRequested || attempt >= settings.MaxRetries)
            {
                return;
            }

            if (proxy.ProxiedDestination is { } failed)
            {
                tried.Add(failed);
            }

            var remaining = candidates.Where(destination => !tried.Contains(destination)).ToList();
            if (remaining.Count == 0 || (context.Request.Body.CanSeek is false && context.Request.ContentLength is > 0))
            {
                return;
            }

            LogRetrying(logger, proxy.Route.Config.ClusterId ?? "unknown", context.Request.Method, error.Exception);

            // Back to the state before the first attempt: no error, no status, the body from the start.
            context.Features.Set<IForwarderErrorFeature>(null);
            context.Response.StatusCode = StatusCodes.Status200OK;
            proxy.ProxiedDestination = null;
            proxy.AvailableDestinations = remaining;
            if (context.Request.Body.CanSeek)
            {
                context.Request.Body.Position = 0;
            }
        }
    }

    /// <summary>
    /// A failure that left no response: <see cref="ForwarderError.Request"/>, or a connect timeout (YARP reports it as
    /// <see cref="ForwarderError.RequestTimedOut"/>, like a response that took too long; only the connect timeout carries
    /// a <see cref="TimeoutException"/>, the activity timeout is a plain cancellation, and is not retried).
    /// </summary>
    public static bool IsFailureBeforeSending(IForwarderErrorFeature error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Error switch
        {
            ForwarderError.Request => true,
            ForwarderError.RequestTimedOut => error.Exception is OperationCanceledException { InnerException: TimeoutException },
            _ => false,
        };
    }

    /// <summary><c>GET</c>, <c>HEAD</c>, or a <c>POST</c> with an <c>Idempotency-Key</c>; never a WebSocket upgrade.</summary>
    public static bool IsRetryable(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.WebSockets.IsWebSocketRequest)
        {
            return false;
        }

        var method = context.Request.Method;
        return HttpMethods.IsGet(method) || HttpMethods.IsHead(method)
            || (HttpMethods.IsPost(method) && IdempotencyKeyGuardMiddleware.HasKey(context.Request));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Forwarding {Method} to cluster {Cluster} failed before a response; retrying on another destination")]
    private static partial void LogRetrying(ILogger logger, string cluster, string method, Exception? exception);
}
