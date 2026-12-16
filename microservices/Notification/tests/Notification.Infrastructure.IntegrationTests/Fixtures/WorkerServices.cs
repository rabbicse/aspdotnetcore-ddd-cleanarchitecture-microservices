using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Notification.Application;

namespace Notification.Infrastructure.IntegrationTests.Fixtures;

/// <summary>Composes the worker's services the way Notification.Worker's Program.cs does, from settings.</summary>
internal static class WorkerServices
{
    public static ServiceProvider Build(string databaseConnection, string smtpHost, int smtpPort, params (string Key, string? Value)[] settings)
    {
        var values = new Dictionary<string, string?>
        {
            ["ConnectionStrings:NotificationConnection"] = databaseConnection,
            ["ConnectionStrings:Kafka"] = "localhost:1",
            ["Messaging:Consumer:Enabled"] = "false",
            ["Smtp:Host"] = smtpHost,
            ["Smtp:Port"] = smtpPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Smtp:Timeout"] = "00:00:10",
        };
        foreach (var (key, value) in settings)
        {
            values[key] = value;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddApplications();
        services.AddNotificationInfrastructureServices(configuration);
        services.AddNotificationConsumers(configuration);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    /// <summary>A loopback port nothing listens on (it was free a moment ago): a mail server that is down.</summary>
    public static int ClosedPort()
    {
        using var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        var port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }
}
