using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace Gateway.API.RateLimiting;

public static class RateLimitingExtensions
{
    /// <summary>
    /// The global edge limiter and the route policies <c>strict</c> and <c>sockets</c> (always registered: YARP checks
    /// that every <c>RateLimiterPolicy</c> a route names exists, also when limiting is off). A refusal is <c>429</c>
    /// with <c>Retry-After</c> and a problem body.
    /// </summary>
    public static WebApplicationBuilder AddEdgeRateLimiting(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.Configure<RateLimitingOptions>(builder.Configuration.GetSection(RateLimitingOptions.SectionName));
        builder.Services.AddSingleton<TokenBucketStore>();
        builder.Services.AddSingleton<ITokenBucketStore>(services => services.GetRequiredService<TokenBucketStore>());
        builder.Services.AddSingleton<EdgeRateLimiter>();

        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy<string, StrictRateLimiterPolicy>(RateLimitTiers.StrictPolicy);
            options.AddPolicy<string, SocketsRateLimiterPolicy>(RateLimitTiers.SocketsPolicy);
            options.OnRejected = WriteRejectionAsync;
        });
        builder.Services.AddOptions<RateLimiterOptions>()
            .Configure<EdgeRateLimiter>((options, limiter) => options.GlobalLimiter = limiter);

        return builder;
    }

    private static async ValueTask WriteRejectionAsync(OnRejectedContext rejected, CancellationToken cancellationToken)
    {
        var context = rejected.HttpContext;
        if (rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            context.Response.Headers.RetryAfter =
                Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        }

        await context.RequestServices.GetRequiredService<IProblemDetailsService>().TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            ProblemDetails =
            {
                Status = StatusCodes.Status429TooManyRequests,
                Title = "Too many requests",
                Detail = "The client's request rate limit was exceeded. Retry after the time in Retry-After.",
            },
        }).ConfigureAwait(false);
    }
}
