using Microsoft.Extensions.Options;

namespace Gateway.API.Edge;

/// <summary>
/// Answers <c>413</c> with a problem body when the declared <c>Content-Length</c> is over
/// <see cref="RequestLimitsOptions.MaxRequestBodySize"/>, before anything is forwarded. A chunked body without a
/// length is cut off by Kestrel's own limit while it is read.
/// </summary>
public sealed class RequestSizeGuardMiddleware(RequestDelegate next, IOptions<RequestLimitsOptions> options)
{
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var limit = options.Value.MaxRequestBodySize;
        if (context.Request.ContentLength is { } length && length > limit)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            await context.RequestServices.GetRequiredService<IProblemDetailsService>().TryWriteAsync(new ProblemDetailsContext
            {
                HttpContext = context,
                ProblemDetails =
                {
                    Status = StatusCodes.Status413PayloadTooLarge,
                    Title = "Request body too large",
                    Detail = $"The request body may be at most {limit} bytes.",
                },
            }).ConfigureAwait(false);
            return;
        }

        await next(context).ConfigureAwait(false);
    }
}
