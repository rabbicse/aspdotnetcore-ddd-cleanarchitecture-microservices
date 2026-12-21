using Microsoft.Extensions.Options;
using Yarp.ReverseProxy.Model;

namespace Gateway.API.Edge;

/// <summary>
/// Runs in YARP's proxy pipeline. On a route and method listed in <see cref="IdempotencyKeyOptions.RequiredOn"/> (the
/// money-moving POSTs, whose clients always send the header), a request without a non-blank
/// <c>Idempotency-Key</c> is answered <c>400</c> with a problem body and never forwarded. The service still validates
/// the key and stores it (docs/idempotency.md); this only stops a keyless retry storm at the edge, and it is what makes
/// the gateway's own retries safe for these POSTs.
/// </summary>
public sealed class IdempotencyKeyGuardMiddleware(RequestDelegate next, IOptionsMonitor<IdempotencyKeyOptions> options)
{
    public const string HeaderName = "Idempotency-Key";

    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (IsRequired(context, options.CurrentValue) && !HasKey(context.Request))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.RequestServices.GetRequiredService<IProblemDetailsService>().TryWriteAsync(new ProblemDetailsContext
            {
                HttpContext = context,
                ProblemDetails =
                {
                    Status = StatusCodes.Status400BadRequest,
                    Title = "Idempotency-Key required",
                    Detail = $"This request moves money: send an {HeaderName} header (a new one per operation, the same one when retrying it).",
                },
            }).ConfigureAwait(false);
            return;
        }

        await next(context).ConfigureAwait(false);
    }

    public static bool HasKey(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var values = request.Headers[HeaderName];
        return values.Count == 1 && !string.IsNullOrWhiteSpace(values[0]);
    }

    private static bool IsRequired(HttpContext context, IdempotencyKeyOptions options)
    {
        if (options.RequiredOn.Length == 0)
        {
            return false;
        }

        var routeId = context.GetReverseProxyFeature().Route.Config.RouteId;
        foreach (var required in options.RequiredOn)
        {
            if (string.Equals(required.Route, routeId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(required.Method, context.Request.Method, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
