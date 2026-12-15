using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

namespace KYC.Infrastructure.IntegrationTests.Fixtures;

/// <summary>
/// One DistCache container per test class. DistCache speaks the Redis protocol, so the cache project's StackExchange.Redis
/// client talks to it unchanged; the container runs with a password, as it does in Compose.
/// </summary>
public sealed class DistCacheFixture : IAsyncLifetime
{
    private const int Port = 6379;
    private const string Password = "distcache-test-password";

    private readonly IContainer _container = new ContainerBuilder()
        .WithImage(Environment.GetEnvironmentVariable("KYC_TEST_DISTCACHE_IMAGE") ?? "ghcr.io/rabbicse/distcache:2.0.0")
        .WithEnvironment("DISTCACHE_PASSWORD", Password)
        .WithPortBinding(Port, assignRandomHostPort: true)
        .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("ready to accept connections"))
        .Build();

    public string ConnectionString =>
        $"{_container.Hostname}:{_container.GetMappedPublicPort(Port)},password={Password},abortConnect=false";

    public Task InitializeAsync() => _container.StartAsync();

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();
}
