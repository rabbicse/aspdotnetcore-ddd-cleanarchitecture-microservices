using Microsoft.AspNetCore.Mvc;
using Wallet.Application.Abstractions.ReadConsistency;
using Wallet.Infrastructure.Persistence.Reads;

namespace Wallet.API.Http;

/// <summary>
/// Read-your-writes over HTTP (microservices/Wallet/docs/api.md, "Reading your own writes"). A successful write
/// (any 2xx answer to a method other than GET, HEAD, OPTIONS or TRACE) carries <c>X-Read-After</c>: the primary's log
/// position after the commit. A GET or HEAD that sends it back first waits, up to
/// <c>Wallet:ReadConsistency:WaitTimeout</c>, for the standby to replay that far, and reads from the primary if it
/// does not (<see cref="ReadAfterWriteRouter"/>). With several shards it may carry one position per shard, comma
/// separated. A malformed value is 400. Without the header a GET reads the standby
/// as it is, which may be slightly behind.
/// </summary>
/// <remarks>
/// It runs after authentication and authorization, so an anonymous or forbidden caller cannot make the API wait.
/// </remarks>
internal sealed partial class ReadAfterMiddleware(RequestDelegate next, ILogger<ReadAfterMiddleware> logger)
{
    public const string HeaderName = "X-Read-After";

    public async Task InvokeAsync(HttpContext context, IProblemDetailsService problemDetails)
    {
        ArgumentNullException.ThrowIfNull(context);
        var request = context.Request;

        if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))
        {
            var values = request.Headers[HeaderName];
            if (values.Count > 0)
            {
                // One position, or one per shard the client wrote to: "wallet:0/16B3748, wallet_02:0/2A1F00".
                if (values.Count > 1 || !ReadPosition.TryParseList(values[0], out var positions))
                {
                    await RefuseAsync(context, problemDetails).ConfigureAwait(false);
                    return;
                }

                await context.RequestServices.GetRequiredService<ReadAfterWriteRouter>()
                    .PrepareAsync(positions, context.RequestAborted).ConfigureAwait(false);
            }
        }
        else if (!HttpMethods.IsOptions(request.Method) && !HttpMethods.IsTrace(request.Method))
        {
            context.Response.OnStarting(() => AddWritePositionAsync(context));
        }

        await next(context).ConfigureAwait(false);
    }

    // The commit is done by the time the answer starts; the position is read on the write connection after it.
    private async Task AddWritePositionAsync(HttpContext context)
    {
        if (context.Response.StatusCode is < 200 or > 299)
        {
            return;
        }

        try
        {
            var position = await context.RequestServices.GetRequiredService<IReadConsistency>()
                .GetWritePositionAsync(context.RequestAborted).ConfigureAwait(false);
            if (position is not null)
            {
                context.Response.Headers[HeaderName] = position.Token; // <shard>:<lsn>
            }
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The client went away.
        }
#pragma warning disable CA1031 // The write succeeded; a missing position only makes the next read possibly stale.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            LogWritePositionFailed(logger, exception);
        }
    }

    private static async Task RefuseAsync(HttpContext context, IProblemDetailsService problemDetails)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await problemDetails.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            ProblemDetails = new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = $"The {HeaderName} header is invalid.",
                Detail = $"{HeaderName} must be log positions exactly as writes returned them, at most one per shard, separated by commas (for example wallet:0/16B3748, wallet_02:0/2A1F00).",
            },
        }).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The write succeeded but its X-Read-After position is missing.")]
    private static partial void LogWritePositionFailed(ILogger logger, Exception exception);
}

internal static class ReadAfterMiddlewareExtensions
{
    /// <summary>Adds <see cref="ReadAfterMiddleware"/>; call it after authorization.</summary>
    public static IApplicationBuilder UseReadAfterWrites(this IApplicationBuilder app) =>
        app.UseMiddleware<ReadAfterMiddleware>();
}
