using Elastic.Clients.Elasticsearch;
using Elastic.Transport;
using Testcontainers.Elasticsearch;

namespace KYC.Infrastructure.IntegrationTests.Fixtures;

/// <summary>One single-node Elasticsearch 8.15 container per test class (security on, self-signed TLS).</summary>
public sealed class ElasticsearchFixture : IAsyncLifetime
{
    private readonly ElasticsearchContainer _container = new ElasticsearchBuilder()
        .WithImage("docker.elastic.co/elasticsearch/elasticsearch:8.15.0")
        .Build();

    public string ConnectionString => _container.GetConnectionString();

    /// <summary>
    /// A client for the container. The container's certificate is self-signed, so only this test client accepts any
    /// certificate; production code never does.
    /// </summary>
    public ElasticsearchClient CreateClient(string defaultIndex)
    {
        var uri = new Uri(ConnectionString);
        var credentials = uri.UserInfo.Split(':', 2);
        var node = new UriBuilder(uri) { UserName = "", Password = "" }.Uri;

        var settings = new ElasticsearchClientSettings(node)
            .DefaultIndex(defaultIndex)
            .Authentication(new BasicAuthentication(Uri.UnescapeDataString(credentials[0]), Uri.UnescapeDataString(credentials[1])))
            .ServerCertificateValidationCallback(CertificateValidations.AllowAll);

        return new ElasticsearchClient(settings);
    }

    public Task InitializeAsync() => _container.StartAsync();

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();
}
