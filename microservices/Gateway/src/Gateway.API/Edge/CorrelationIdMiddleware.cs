using System.Diagnostics;

namespace Gateway.API.Edge;

/// <summary>
/// Gives every request an <c>X-Correlation-Id</c>: the caller's, when it is a sane value, otherwise a new one (the
/// trace id of the request's span when there is one, so the two match in logs and Jaeger). The id is forwarded to the
/// service, returned on the response, tagged on the request's span and put in the logging scope. It complements the
/// W3C <c>traceparent</c>, which the forwarder propagates on its own: the correlation id survives a client that does no
/// tracing and is easy to quote in a support request.
/// </summary>
public sealed class CorrelationIdMiddleware(RequestDelegate next, ILogger<CorrelationIdMiddleware> logger)
{
    public const string HeaderName = "X-Correlation-Id";

    /// <summary>Longest accepted caller-supplied id; longer ones are replaced.</summary>
    public const int MaxLength = 128;

    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var correlationId = Accept(context.Request.Headers[HeaderName]) ?? NewId();

        // Replaces whatever the caller sent (several values, an oversized one), so the service sees exactly one.
        context.Request.Headers[HeaderName] = correlationId;
        Activity.Current?.SetTag("correlation.id", correlationId);
        context.Response.OnStarting(() =>
        {
            // After the forwarder copied the service's response headers: the gateway's value wins.
            context.Response.Headers[HeaderName] = correlationId;
            return Task.CompletedTask;
        });

        using (logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId }))
        {
            await next(context).ConfigureAwait(false);
        }
    }

    /// <summary>A single value of 1–128 characters from <c>[A-Za-z0-9._:-]</c>, else <c>null</c>.</summary>
    public static string? Accept(Microsoft.Extensions.Primitives.StringValues values)
    {
        if (values.Count != 1 || values[0] is not { Length: > 0 and <= MaxLength } value)
        {
            return null;
        }

        foreach (var c in value)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or ':'))
            {
                return null;
            }
        }

        return value;
    }

    private static string NewId() =>
        Activity.Current is { IdFormat: ActivityIdFormat.W3C } activity
            ? activity.TraceId.ToHexString()
            : Guid.NewGuid().ToString("N");
}
