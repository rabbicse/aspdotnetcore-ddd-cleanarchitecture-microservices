using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Gateway.API.Tests;

/// <summary>
/// The gateway on Kestrel in the <c>Testing</c> environment, its routes from appsettings.json, with the destinations
/// rewired: <c>kyc</c>, <c>wallet</c>, <c>screening</c> and <c>realtime</c> go to running fake services, every other
/// cluster to a port nothing listens on (a service that is not running). Subclasses change settings in
/// <see cref="Configure"/> and may start more fakes before calling the base <see cref="InitializeAsync"/>.
/// </summary>
public class GatewayFixture : IAsyncLifetime
{
    public static readonly string[] Clusters = ["kyc", "wallet", "screening", "payout", "analytics", "accounting", "realtime"];

    private Factory? _factory;

    public FakeService Kyc { get; private set; } = null!;

    public FakeService Wallet { get; private set; } = null!;

    public FakeService Realtime { get; private set; } = null!;

    public FakeService Screening { get; private set; } = null!;

    /// <summary>The gateway's own address (Kestrel on a loopback port).</summary>
    public Uri Address { get; private set; } = null!;

    /// <summary>A plain client on the gateway's real socket (not the in-memory test server).</summary>
    public HttpClient CreateClient() =>
        new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = Address };

    public IServiceProvider Services => _factory!.Services;

    public virtual async Task InitializeAsync()
    {
        Kyc = await FakeService.StartAsync();
        Wallet = await FakeService.StartAsync();
        Realtime = await FakeService.StartAsync();
        Screening = await FakeService.StartAsync();

        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Limits:MaxRequestBodySize"] = "1024",
            ["RateLimiting:TokenLimit"] = "1000",
            ["RateLimiting:TokensPerPeriod"] = "1000",
        };
        foreach (var cluster in Clusters)
        {
            var address = cluster switch
            {
                "kyc" => Kyc.Address,
                "wallet" => Wallet.Address,
                "realtime" => Realtime.Address,
                "screening" => Screening.Address,
                _ => FakeService.UnusedAddress(),
            };
            settings[$"ReverseProxy:Clusters:{cluster}:Destinations:primary:Address"] = address.ToString();
        }

        Configure(settings);
        _factory = CreateFactory(settings);
        _factory.UseKestrel(0); // any free loopback port
        _factory.StartServer();
        // Port 0: Kestrel picked a free port; read it back from the server.
        var addresses = _factory.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!;
        Address = new Uri(addresses.Addresses.First().Replace("[::]", "127.0.0.1", StringComparison.Ordinal) + "/");
    }

    /// <summary>Adds or changes settings before the gateway starts.</summary>
    protected virtual void Configure(IDictionary<string, string?> settings)
    {
    }

    protected virtual Factory CreateFactory(IReadOnlyDictionary<string, string?> settings) => new(settings);

    public virtual async Task DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        await Kyc.DisposeAsync();
        await Wallet.DisposeAsync();
        await Realtime.DisposeAsync();
        await Screening.DisposeAsync();
    }

    public class Factory(IReadOnlyDictionary<string, string?> settings) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            ArgumentNullException.ThrowIfNull(builder);
            builder.UseEnvironment("Testing");
            foreach (var (key, value) in settings)
            {
                builder.UseSetting(key, value);
            }
        }
    }
}
