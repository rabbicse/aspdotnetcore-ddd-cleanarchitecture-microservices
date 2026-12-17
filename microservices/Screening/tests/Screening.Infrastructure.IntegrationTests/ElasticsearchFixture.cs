using Elastic.Clients.Elasticsearch;
using Elastic.Transport;
using Testcontainers.Elasticsearch;

namespace Screening.Infrastructure.IntegrationTests;

/// <summary>
/// One single-node Elasticsearch 8.15 container per test class (the compose stack's version; security on, self-signed
/// TLS), as in KYC. No plugins: the indices use built-in analysis only.
/// </summary>
public sealed class ElasticsearchFixture : IAsyncLifetime
{
    // Override with SCREENING_TEST_ELASTICSEARCH_IMAGE to use an image that is already pulled.
    private readonly ElasticsearchContainer _container = new ElasticsearchBuilder(
            Environment.GetEnvironmentVariable("SCREENING_TEST_ELASTICSEARCH_IMAGE") ?? "docker.elastic.co/elasticsearch/elasticsearch:8.15.0")
        .Build();

    /// <summary>
    /// A client for the container. Its certificate is self-signed, so only this test client accepts any certificate;
    /// production code never does.
    /// </summary>
    public ElasticsearchClient CreateClient()
    {
        var uri = new Uri(_container.GetConnectionString());
        var credentials = uri.UserInfo.Split(':', 2);
        var node = new UriBuilder(uri) { UserName = "", Password = "" }.Uri;

        var settings = new ElasticsearchClientSettings(node)
            .Authentication(new BasicAuthentication(Uri.UnescapeDataString(credentials[0]), Uri.UnescapeDataString(credentials[1])))
            .ServerCertificateValidationCallback(CertificateValidations.AllowAll);

        return new ElasticsearchClient(settings);
    }

    public Task InitializeAsync() => _container.StartAsync();

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();
}
