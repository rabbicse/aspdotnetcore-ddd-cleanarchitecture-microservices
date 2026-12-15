using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace KYC.Search.Elasticsearch.Infrastructure.Index;

/// <summary>
/// Creates the search index at startup, in the background so an unreachable Elasticsearch never blocks or fails the
/// API. If it fails here, the projection creates the index on its first write instead.
/// </summary>
public sealed class SearchIndexInitializer(
    ICustomerSearchIndex index,
    ILogger<SearchIndexInitializer> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await index.EnsureIndexAsync(stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not create the search index at startup; it will be created on the first write");
        }
    }
}
