using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace Gateway.API.Edge;

/// <summary>
/// The peers whose <c>X-Forwarded-*</c> the gateway believes: fixed addresses and networks, plus the current addresses
/// of <see cref="GatewayForwardedHeadersOptions.KnownProxyHosts"/> (refreshed by <see cref="TrustedProxyRefresher"/>).
/// A snapshot is swapped atomically, so requests read it without locks.
/// </summary>
public sealed partial class TrustedProxySet(IOptions<GatewayForwardedHeadersOptions> options, ILogger<TrustedProxySet> logger)
{
    private readonly GatewayForwardedHeadersOptions _options = options.Value;
    private readonly IPAddress[] _fixed = [.. options.Value.KnownProxies.Select(value => Normalize(IPAddress.Parse(value)))];
    private readonly System.Net.IPNetwork[] _networks = [.. options.Value.KnownNetworks.Select(System.Net.IPNetwork.Parse)];
    private volatile IPAddress[] _resolved = [];

    public bool IsTrusted(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        var normalized = Normalize(address);
        if (Array.IndexOf(_fixed, normalized) >= 0 || Array.IndexOf(_resolved, normalized) >= 0)
        {
            return true;
        }

        foreach (var network in _networks)
        {
            if (network.Contains(normalized))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Resolves <see cref="GatewayForwardedHeadersOptions.KnownProxyHosts"/> again; a name that fails trusts nothing.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        var addresses = new HashSet<IPAddress>();
        foreach (var host in _options.KnownProxyHosts)
        {
            try
            {
                foreach (var address in await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false))
                {
                    addresses.Add(Normalize(address));
                }
            }
            catch (SocketException ex)
            {
                LogUnresolved(logger, host, ex.SocketErrorCode);
            }
        }

        _resolved = [.. addresses];
    }

    /// <summary>IPv4-mapped IPv6 (<c>::ffff:10.0.0.5</c>, as a dual-stack socket reports it) compares as IPv4.</summary>
    public static IPAddress Normalize(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Trusted proxy host {Host} does not resolve ({Error}); it is not trusted until it does")]
    private static partial void LogUnresolved(ILogger logger, string host, SocketError error);
}

/// <summary>Re-resolves the trusted proxy host names periodically (containers get new addresses when they restart).</summary>
public sealed class TrustedProxyRefresher(TrustedProxySet proxies, IOptions<GatewayForwardedHeadersOptions> options) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.Value.KnownProxyHosts.Length == 0)
        {
            return;
        }

        using var timer = new PeriodicTimer(options.Value.HostRefreshPeriod);
        do
        {
            await proxies.RefreshAsync(stoppingToken).ConfigureAwait(false);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}

/// <summary>
/// The client's real address behind trusted proxies. When the immediate peer is trusted, <c>X-Forwarded-For</c> is
/// walked from the right: each entry a trusted proxy appended replaces the peer, until an untrusted address (the
/// client), a malformed entry, or <see cref="GatewayForwardedHeadersOptions.ForwardLimit"/> hops. From an untrusted
/// peer the headers are ignored, so a client cannot pick its own rate-limit bucket. The result becomes
/// <see cref="ConnectionInfo.RemoteIpAddress"/>, which the rate limiter partitions by and the forwarder sends on as
/// <c>X-Forwarded-For</c> (replacing what came in).
/// </summary>
public sealed class TrustedForwardedHeadersMiddleware(
    RequestDelegate next, TrustedProxySet proxies, IOptions<GatewayForwardedHeadersOptions> options)
{
    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        Apply(context, proxies, options.Value.ForwardLimit);
        return next(context);
    }

    public static void Apply(HttpContext context, TrustedProxySet proxies, int forwardLimit)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(proxies);

        var peer = context.Connection.RemoteIpAddress;
        if (peer is null || !proxies.IsTrusted(peer))
        {
            return;
        }

        var entries = Split(context.Request.Headers["X-Forwarded-For"]);
        var hops = 0;
        for (var i = entries.Count - 1; i >= 0 && hops < forwardLimit; i--)
        {
            if (!TryParse(entries[i], out var address))
            {
                break;
            }

            peer = address;
            hops++;
            if (!proxies.IsTrusted(address))
            {
                break;
            }
        }

        if (hops == 0)
        {
            return;
        }

        context.Connection.RemoteIpAddress = peer;
        var proto = Split(context.Request.Headers["X-Forwarded-Proto"]);
        if (proto.Count > 0 && proto[^1] is "http" or "https")
        {
            context.Request.Scheme = proto[^1];
        }
    }

    private static List<string> Split(StringValues values)
    {
        var entries = new List<string>();
        foreach (var value in values)
        {
            if (string.IsNullOrEmpty(value))
            {
                continue;
            }

            foreach (var part in value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                entries.Add(part);
            }
        }

        return entries;
    }

    /// <summary>An address, optionally with a port (<c>203.0.113.7:4711</c>, <c>[2001:db8::1]:443</c>).</summary>
    private static bool TryParse(string value, out IPAddress address)
    {
        if (IPAddress.TryParse(value, out var plain))
        {
            address = TrustedProxySet.Normalize(plain);
            return true;
        }

        if (IPEndPoint.TryParse(value, out var endpoint))
        {
            address = TrustedProxySet.Normalize(endpoint.Address);
            return true;
        }

        address = IPAddress.None;
        return false;
    }
}
