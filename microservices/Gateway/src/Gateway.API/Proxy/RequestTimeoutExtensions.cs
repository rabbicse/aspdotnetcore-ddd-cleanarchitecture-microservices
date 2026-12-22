using Microsoft.AspNetCore.Http.Timeouts;

namespace Gateway.API.Proxy;

/// <summary>Named request timeouts the routes pick with <c>TimeoutPolicy</c> (configuration section <c>RequestTimeouts</c>).</summary>
public sealed class GatewayTimeoutOptions
{
    public const string SectionName = "RequestTimeouts";

    /// <summary>Policy name to timeout, e.g. <c>"standard": "00:00:30"</c>. A route without a policy has no timeout.</summary>
    public Dictionary<string, TimeSpan> Policies { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public static class RequestTimeoutExtensions
{
    /// <summary>
    /// ASP.NET Core request timeouts, one named policy per <c>RequestTimeouts:Policies</c> entry. When one fires, the
    /// forwarded call is cancelled and the client gets <c>504</c> with a problem body (<see cref="ProxyErrorMiddleware"/>,
    /// or the policy's own writer if the cancellation surfaces as an exception). The WebSocket route uses
    /// <c>TimeoutPolicy: Disable</c>; YARP also lifts the timeout once a connection is upgraded.
    /// </summary>
    public static WebApplicationBuilder AddGatewayTimeouts(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        var settings = builder.Configuration.GetSection(GatewayTimeoutOptions.SectionName).Get<GatewayTimeoutOptions>() ?? new();
        builder.Services.AddRequestTimeouts(options =>
        {
            foreach (var (name, timeout) in settings.Policies)
            {
                options.AddPolicy(name, new RequestTimeoutPolicy
                {
                    Timeout = timeout,
                    TimeoutStatusCode = StatusCodes.Status504GatewayTimeout,
                    WriteTimeoutResponse = context => ProxyErrorMiddleware.WriteTimeoutAsync(context),
                });
            }
        });
        return builder;
    }
}
