using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.ServiceDiscovery;

namespace Gateway.API.Proxy;

/// <summary>DNS expansion of destinations into replicas (configuration section <c>ServiceDiscovery:Dns</c>).</summary>
public sealed class ReplicaDiscoveryOptions
{
    public const string SectionName = "ServiceDiscovery:Dns";

    public bool Enabled { get; set; } = true;

    /// <summary>How often names are resolved again (replicas come and go). Docker's DNS answers in microseconds.</summary>
    public TimeSpan RefreshPeriod { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary><c>InterNetwork</c> (IPv4, the compose network), <c>InterNetworkV6</c>, or empty for both.</summary>
    public AddressFamily? AddressFamily { get; set; } = System.Net.Sockets.AddressFamily.InterNetwork;
}

/// <summary>
/// Turns each destination whose address is a host name into one destination per address the name resolves to, so
/// <c>http://wallet-api:8080/</c> with three replicas becomes <c>primary[172.18.0.7]</c>, <c>primary[172.18.0.9]</c>, … each
/// sent with <c>Host: wallet-api:8080</c>, load balanced and health checked on its own. Resolved again every
/// <see cref="ReplicaDiscoveryOptions.RefreshPeriod"/>; destinations whose name and address stay the same keep their
/// health state.
/// </summary>
/// <remarks>
/// YARP 2.3 ships the same idea (<c>AddDnsDestinationResolver</c>), but a single name that does not resolve fails the
/// whole proxy configuration: the gateway would not start (or stop following changes) whenever one service of the
/// stack is not running. Here such a destination is kept as configured, unresolved: its requests and health probes
/// fail on their own (<c>502</c>/<c>503</c> for that route only) and it is resolved again on the next refresh.
/// IP literals are passed through unchanged.
/// </remarks>
public sealed partial class ReplicaDestinationResolver(
    IOptionsMonitor<ReplicaDiscoveryOptions> options, ILogger<ReplicaDestinationResolver> logger) : IDestinationResolver
{
    public async ValueTask<ResolvedDestinationCollection> ResolveDestinationsAsync(
        IReadOnlyDictionary<string, DestinationConfig> destinations, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(destinations);
        var settings = options.CurrentValue;
        var results = new Dictionary<string, DestinationConfig>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, destination) in destinations)
        {
            foreach (var (resolvedName, resolved) in await ResolveAsync(settings, name, destination, cancellationToken).ConfigureAwait(false))
            {
                results[resolvedName] = resolved;
            }
        }

        IChangeToken? changeToken = settings.Enabled && settings.RefreshPeriod > TimeSpan.Zero
            ? new CancellationChangeToken(new CancellationTokenSource(settings.RefreshPeriod).Token)
            : null;
        return new ResolvedDestinationCollection(results, changeToken);
    }

    private async Task<IReadOnlyList<(string Name, DestinationConfig Config)>> ResolveAsync(
        ReplicaDiscoveryOptions settings, string name, DestinationConfig destination, CancellationToken cancellationToken)
    {
        if (!settings.Enabled
            || !Uri.TryCreate(destination.Address, UriKind.Absolute, out var address)
            || address.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6)
        {
            return [(name, destination)];
        }

        IPAddress[] addresses;
        try
        {
            addresses = settings.AddressFamily is { } family
                ? await Dns.GetHostAddressesAsync(address.DnsSafeHost, family, cancellationToken).ConfigureAwait(false)
                : await Dns.GetHostAddressesAsync(address.DnsSafeHost, cancellationToken).ConfigureAwait(false);
        }
        catch (SocketException ex)
        {
            LogUnresolved(logger, address.DnsSafeHost, ex.SocketErrorCode);
            return [(name, destination)];
        }

        if (addresses.Length == 0)
        {
            return [(name, destination)];
        }

        var host = destination.Host is { Length: > 0 } configuredHost ? configuredHost : address.Authority;
        Uri? health = destination.Health is { Length: > 0 } healthAddress ? new Uri(healthAddress) : null;
        return [.. addresses
            .Select(ip => ip.ToString())
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(ip => ($"{name}[{ip}]", destination with
            {
                Address = WithHost(address, ip),
                Health = health is null ? destination.Health : WithHost(health, ip),
                Host = host,
            }))];
    }

    private static string WithHost(Uri uri, string ip) => new UriBuilder(uri) { Host = ip }.Uri.ToString();

    [LoggerMessage(Level = LogLevel.Debug, Message = "Destination host {Host} does not resolve ({Error}); kept unresolved until the next refresh")]
    private static partial void LogUnresolved(ILogger logger, string host, SocketError error);
}
