using System.Diagnostics.CodeAnalysis;
using Elastic.Clients.Elasticsearch;
using Elastic.Transport;
using KYC.Application.UseCases.Customers.Repositories;
using KYC.Search.Elasticsearch.Infrastructure.Index;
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
    /// that keeps the index in step with the domain events, and the startup index creation.
    /// </summary>
    /// <remarks>
    /// <c>ConnectionStrings:Elasticsearch</c> is the node URL, e.g. <c>http://localhost:9200</c>. Credentials, when the
    /// cluster has security enabled, go in the URL's user-info (<c>https://user:password@host:9200</c>) and must come
    /// from user-secrets or environment variables, never appsettings.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The connection string is missing or not an absolute URL.</exception>
    public static IServiceCollection AddSearchInfrastructureServices(this IServiceCollection services, IConfiguration configuration)
    {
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

        // One client (and connection pool) for the whole process; the client is thread-safe.
        services.AddSingleton(provider => CreateClient(nodeUri, provider.GetRequiredService<IOptions<SearchOptions>>().Value));
        services.AddSingleton<ElasticsearchCustomerSearch>();
        services.AddSingleton<ICustomerSearch>(provider => provider.GetRequiredService<ElasticsearchCustomerSearch>());
        services.AddSingleton<ICustomerSearchIndex>(provider => provider.GetRequiredService<ElasticsearchCustomerSearch>());
        services.AddHostedService<SearchIndexInitializer>();

        // Registers CustomerSearchProjection (merged with the application layer's MediatR registration).
        services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(typeof(DependencyInjection).Assembly));

        return services;
    }

    /// <summary>A client for <paramref name="nodeUri"/>; user-info in the URL becomes basic authentication.</summary>
    public static ElasticsearchClient CreateClient(Uri nodeUri, SearchOptions options)
    {
        ArgumentNullException.ThrowIfNull(nodeUri);
        ArgumentNullException.ThrowIfNull(options);

        var credentials = nodeUri.UserInfo;
        var node = credentials.Length == 0 ? nodeUri : new UriBuilder(nodeUri) { UserName = "", Password = "" }.Uri;

        var settings = new ElasticsearchClientSettings(node)
            .DefaultIndex(options.IndexAlias)
            .RequestTimeout(options.RequestTimeout);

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
