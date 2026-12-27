using System.Diagnostics;
using System.Globalization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Wallet.Infrastructure.Sharding;

namespace Wallet.API.Http;

/// <summary>
/// A request that failed because its shard's database cannot be reached (<see cref="ShardOutage.IsUnavailable"/>: the
/// primary stopped, restarting, or PgBouncer refusing logins to it) answers <c>503</c> with <c>Retry-After</c>, not
/// <c>500</c>: the request was fine and the same one succeeds once the shard is back. A write is retried with the same
/// <c>Idempotency-Key</c>, so it is applied at most once even if its commit's answer was lost. Registered before
/// <see cref="GlobalExceptionHandler"/>, which answers everything else.
/// </summary>
internal sealed partial class ShardUnavailableExceptionHandler(ILogger<ShardUnavailableExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        if (!ShardOutage.IsUnavailable(exception) || httpContext.RequestAborted.IsCancellationRequested)
        {
            return false;
        }

        LogShardUnavailable(logger, exception, httpContext.Request.Method, httpContext.Request.Path);
        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status503ServiceUnavailable,
            Title = "The wallet's database cannot be reached right now.",
            Detail = "Retry the request in a few seconds (a write with the same Idempotency-Key; it is applied at most once).",
            Instance = httpContext.Request.Path,
        };
        problem.Extensions["traceId"] = Activity.Current?.Id ?? httpContext.TraceIdentifier;

        httpContext.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        httpContext.Response.Headers.RetryAfter =
            ((int)Math.Ceiling(ShardOutage.RetryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        await httpContext.Response.WriteAsJsonAsync(
            problem, problem.GetType(), options: null, contentType: "application/problem+json", cancellationToken).ConfigureAwait(false);
        return true;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Method} {Path}: the shard's database cannot be reached; answered 503")]
    private static partial void LogShardUnavailable(ILogger logger, Exception exception, string method, PathString path);
}
