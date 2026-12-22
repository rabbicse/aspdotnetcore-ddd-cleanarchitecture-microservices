using Elastic.Clients.Elasticsearch;
using Elastic.Transport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Screening.Application.UseCases.Sanctions.Repositories;
using Screening.Application.UseCases.Screenings.Repositories;
using Screening.Search.Elasticsearch.Infrastructure.Cdc;
using Screening.Search.Elasticsearch.Infrastructure.Health;
using Screening.Search.Elasticsearch.Infrastructure.Index;

namespace Screening.Search.Elasticsearch.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// The Elasticsearch node URL (<c>ConnectionStrings:Elasticsearch</c>), e.g. <c>http://localhost:9200</c>, or several
    /// separated by commas for a cluster (<see cref="ElasticsearchNodes"/>; the ha overlay names all three nodes).
    /// </summary>
    public const string ConnectionStringName = "Elasticsearch";

    /// <summary>
    /// Registers Screening's search read model: the client, <see cref="ISanctionsMatcher"/> (customer screening's
    /// candidates, the admin lookup, the index fingerprint), <see cref="IScreeningCheckSearch"/>, and the startup index
    /// creation. Credentials, if the cluster has security on, go in the URL's user-info and come from secrets.
    /// </summary>
    /// <exception cref="InvalidOperationException">The connection string is missing or not an absolute URL.</exception>
    public static IServiceCollection AddScreeningSearch(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var nodes = ElasticsearchNodes.Parse(configuration.GetConnectionString(ConnectionStringName), ConnectionStringName);

        services.AddOptions<SearchOptions>()
            .Bind(configuration.GetSection(SearchOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton(provider => CreateClient(nodes, provider.GetRequiredService<IOptions<SearchOptions>>().Value));
        services.AddSingleton<SearchIndexManager>();
        services.AddSingleton<ISearchDocumentStore, ElasticsearchDocumentStore>();
        services.AddSingleton<ISanctionsMatcher, ElasticsearchSanctionsMatcher>();
        services.AddSingleton<IScreeningCheckSearch, ElasticsearchScreeningCheckSearch>();
        services.AddHostedService<SearchIndexInitializer>();
        return services;
    }

    /// <summary>
    /// Registers Screening.Worker's CDC indexer (Debezium topics → Elasticsearch) when <c>Search:Cdc:Enabled</c> is true,
    /// and, always, the <c>sanctions-index</c> readiness check (tag <c>ready</c>): the worker is ready only while the
    /// sanctions index is in step with the table.
    /// </summary>
    public static IServiceCollection AddScreeningCdcIndexer(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<CdcOptions>().Bind(configuration.GetSection(CdcOptions.SectionName)).ValidateDataAnnotations();
        services.AddOptions<CdcKafkaOptions>().Configure(options =>
        {
            options.BootstrapServers = configuration["Messaging:Kafka:BootstrapServers"] is { Length: > 0 } servers
                ? servers
                : configuration.GetConnectionString("Kafka") ?? string.Empty;
            options.ClientId = configuration["Search:Cdc:ClientId"] ?? "screening-indexer";
        });
        services.AddSingleton<CdcIndexer>();

        if (configuration.GetValue<bool>($"{CdcOptions.SectionName}:Enabled"))
        {
            services.AddHostedService<CdcIndexerService>();
        }

        services.AddHealthChecks().AddCheck<SanctionsIndexHealthCheck>(SanctionsIndexHealthCheck.Name, tags: ["ready"]);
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
    /// round-robins over them (starting at a random one), marks a node that fails as dead for a while (pinging it before
    /// it is used again) and retries the request on the next one. No sniffing: the nodes' publish addresses are
    /// container addresses that a client outside the network cannot reach.
    /// </summary>
    public static ElasticsearchClient CreateClient(ElasticsearchNodes nodes, SearchOptions options)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(options);

        NodePool pool = nodes.Uris.Count == 1 ? new SingleNodePool(nodes.Uris[0]) : new StaticNodePool(nodes.Uris, randomize: true);
        var settings = new ElasticsearchClientSettings(pool).RequestTimeout(options.RequestTimeout);

        if (nodes.UserName is not null)
        {
            settings = settings.Authentication(new BasicAuthentication(nodes.UserName, nodes.Password ?? string.Empty));
        }

        return new ElasticsearchClient(settings);
    }
}
