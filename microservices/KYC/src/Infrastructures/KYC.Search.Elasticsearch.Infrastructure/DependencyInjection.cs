using System.Diagnostics.CodeAnalysis;
using Elastic.Clients.Elasticsearch;
using Elastic.Transport;
using KYC.Application.UseCases.Customers.Projections;
using KYC.Application.UseCases.Customers.Repositories;
using KYC.Search.Elasticsearch.Infrastructure.Index;
using KYC.Search.Elasticsearch.Infrastructure.Projections;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace KYC.Search.Elasticsearch.Infrastructure;

[ExcludeFromCodeCoverage]
public static class DependencyInjection
{
    public const string ConnectionStringName = "Elasticsearch";

    /// <summary>
    /// Registers customer search on Elasticsearch: the client, <see cref="ICustomerSearch"/> (query side), the projection
    /// that keeps the index in step with the customers (run by KYC.Worker), and the startup index creation.
    /// </summary>
    /// <remarks>
    /// <c>ConnectionStrings:Elasticsearch</c> is the node URL, e.g. <c>http://localhost:9200</c>, or several separated by
    /// commas for a cluster (<see cref="ElasticsearchNodes"/>): the client then spreads requests over them and fails over
    /// when one is down. Credentials, when the cluster has security enabled, go in the URL's user-info
    /// (<c>https://user:password@host:9200</c>) and must come from user-secrets or environment variables, never
    /// appsettings.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The connection string is missing or not an absolute URL.</exception>
    public static IServiceCollection AddSearchInfrastructureServices(this IServiceCollection services, IConfiguration configuration)
    {
        var nodes = ElasticsearchNodes.Parse(configuration.GetConnectionString(ConnectionStringName), ConnectionStringName);

        services.AddOptions<SearchOptions>()
            .Bind(configuration.GetSection(SearchOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        // One client (and connection pool) for the whole process; the client is thread-safe.
        services.AddSingleton(provider => CreateClient(nodes, provider.GetRequiredService<IOptions<SearchOptions>>().Value));
        services.AddSingleton<ElasticsearchCustomerSearch>();
        services.AddSingleton<ICustomerSearch>(provider => provider.GetRequiredService<ElasticsearchCustomerSearch>());
        services.AddSingleton<ICustomerSearchIndex>(provider => provider.GetRequiredService<ElasticsearchCustomerSearch>());
        services.AddHostedService<SearchIndexInitializer>();

        services.AddScoped<ICustomerProjection, SearchCustomerProjection>();

        return services;
    }

    /// <summary>A client for one node; user-info in the URL becomes basic authentication.</summary>
    public static ElasticsearchClient CreateClient(Uri nodeUri, SearchOptions options)
    {
        ArgumentNullException.ThrowIfNull(nodeUri);
        return CreateClient(ElasticsearchNodes.Parse(nodeUri.OriginalString, ConnectionStringName), options);
    }

    /// <summary>
    /// A client for <paramref name="nodes"/>. One node: a single-node pool, as before. Several: a static pool that
    /// round-robins over them (starting at a random one, so replicas do not all start on the same node), marks a node
    /// that fails as dead for a while (pinging it before it is used again) and retries the request on the next one.
    /// No sniffing: the nodes' publish addresses are container addresses that a client outside the network cannot reach.
    /// </summary>
    public static ElasticsearchClient CreateClient(ElasticsearchNodes nodes, SearchOptions options)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(options);

        NodePool pool = nodes.Uris.Count == 1 ? new SingleNodePool(nodes.Uris[0]) : new StaticNodePool(nodes.Uris, randomize: true);
        var settings = new ElasticsearchClientSettings(pool)
            .DefaultIndex(options.IndexAlias)
            .RequestTimeout(options.RequestTimeout);

        if (nodes.UserName is not null)
        {
            settings = settings.Authentication(new BasicAuthentication(nodes.UserName, nodes.Password ?? string.Empty));
        }

        return new ElasticsearchClient(settings);
    }
}
