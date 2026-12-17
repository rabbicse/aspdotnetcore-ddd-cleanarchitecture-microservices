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
    /// <summary>The Elasticsearch node URL (<c>ConnectionStrings:Elasticsearch</c>), e.g. <c>http://localhost:9200</c>.</summary>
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

        var connectionString = configuration.GetConnectionString(ConnectionStringName);
        if (!Uri.TryCreate(connectionString, UriKind.Absolute, out var nodeUri))
        {
            throw new InvalidOperationException(
                $"Connection string 'ConnectionStrings:{ConnectionStringName}' must be an absolute URL such as http://localhost:9200.");
        }

        services.AddOptions<SearchOptions>()
            .Bind(configuration.GetSection(SearchOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton(provider => CreateClient(nodeUri, provider.GetRequiredService<IOptions<SearchOptions>>().Value));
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

    /// <summary>A client for <paramref name="nodeUri"/>; user-info in the URL becomes basic authentication.</summary>
    public static ElasticsearchClient CreateClient(Uri nodeUri, SearchOptions options)
    {
        ArgumentNullException.ThrowIfNull(nodeUri);
        ArgumentNullException.ThrowIfNull(options);

        var credentials = nodeUri.UserInfo;
        var node = credentials.Length == 0 ? nodeUri : new UriBuilder(nodeUri) { UserName = "", Password = "" }.Uri;
        var settings = new ElasticsearchClientSettings(node).RequestTimeout(options.RequestTimeout);

        if (credentials.Length > 0)
        {
            var separator = credentials.IndexOf(':', StringComparison.Ordinal);
            var user = Uri.UnescapeDataString(separator < 0 ? credentials : credentials[..separator]);
            var password = separator < 0 ? string.Empty : Uri.UnescapeDataString(credentials[(separator + 1)..]);
            settings = settings.Authentication(new BasicAuthentication(user, password));
        }

        return new ElasticsearchClient(settings);
    }
}
