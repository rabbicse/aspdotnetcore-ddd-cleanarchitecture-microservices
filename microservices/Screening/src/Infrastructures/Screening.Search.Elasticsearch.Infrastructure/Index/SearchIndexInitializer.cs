using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Screening.Search.Elasticsearch.Infrastructure.Index;

/// <summary>
/// Creates the indices at startup, in the background, so an unreachable Elasticsearch never blocks or fails the host.
/// If it fails here, the indexer creates them before its first write.
/// </summary>
public sealed partial class SearchIndexInitializer(SearchIndexManager indices, ILogger<SearchIndexInitializer> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await indices.EnsureIndicesAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (SearchWriteException exception)
        {
            LogFailed(logger, exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not create the search indices at startup; the indexer creates them before its first write")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
