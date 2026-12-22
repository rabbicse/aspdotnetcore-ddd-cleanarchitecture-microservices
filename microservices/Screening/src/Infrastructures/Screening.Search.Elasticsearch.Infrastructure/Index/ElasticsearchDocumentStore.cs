using Elastic.Clients.Elasticsearch;
using Elastic.Clients.Elasticsearch.IndexManagement;
using Elastic.Transport.Products.Elasticsearch;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Screening.Search.Elasticsearch.Infrastructure.Index;

/// <summary>What a versioned write did.</summary>
public enum IndexWriteResult
{
    /// <summary>The change was written.</summary>
    Applied,

    /// <summary>
    /// The index already holds this version or a newer one (a redelivered or out-of-order change): nothing was written,
    /// which is the right outcome.
    /// </summary>
    Stale,
}

/// <summary>
/// Writes documents with <b>external versioning</b>: the version is the change's position in PostgreSQL's WAL (its
/// LSN), so a change only lands if it is newer than what the index holds. A redelivered or reordered change is
/// refused by Elasticsearch itself (409) and reported as <see cref="IndexWriteResult.Stale"/>.
/// </summary>
public interface ISearchDocumentStore
{
    /// <exception cref="SearchWriteException">Elasticsearch could not be reached or failed.</exception>
    Task<IndexWriteResult> IndexAsync<TDocument>(
        string indexAlias, string id, TDocument document, long version, bool waitForRefresh, CancellationToken cancellationToken)
        where TDocument : class;

    /// <summary>Deletes the document if <paramref name="version"/> is newer than the indexed one; without a version, always.</summary>
    /// <exception cref="SearchWriteException">Elasticsearch could not be reached or failed.</exception>
    Task<IndexWriteResult> DeleteAsync(string indexAlias, string id, long? version, bool waitForRefresh, CancellationToken cancellationToken);
}

/// <summary>A write to Elasticsearch failed (unreachable, or an error other than a version conflict). Retry it.</summary>
public sealed class SearchWriteException : Exception
{
    public SearchWriteException() { }

    public SearchWriteException(string message) : base(message) { }

    public SearchWriteException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>Creates Screening's indices (behind their aliases) if they are missing.</summary>
public sealed partial class SearchIndexManager(
    ElasticsearchClient client,
    IOptions<SearchOptions> options,
    ILogger<SearchIndexManager> logger) : IDisposable
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private volatile bool _ready;

    public void Dispose() => _lock.Dispose();

    /// <exception cref="SearchWriteException">Elasticsearch could not be reached or refused to create an index.</exception>
    public async Task EnsureIndicesAsync(CancellationToken cancellationToken)
    {
        if (_ready)
        {
            return;
        }

        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_ready)
            {
                return;
            }

            var settings = options.Value;
            await EnsureAsync(settings.SanctionsAlias, IndexDefinitions.Sanctions(settings.SanctionsIndexName, settings.SanctionsAlias, settings.NumberOfReplicas), cancellationToken)
                .ConfigureAwait(false);
            await EnsureAsync(settings.ChecksAlias, IndexDefinitions.Checks(settings.ChecksIndexName, settings.ChecksAlias, settings.NumberOfReplicas), cancellationToken)
                .ConfigureAwait(false);
            _ready = true;
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task EnsureAsync(string alias, CreateIndexRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var exists = await client.Indices.ExistsAsync(alias, cancellationToken).ConfigureAwait(false);
            if (exists.Exists)
            {
                await ApplyReplicasAsync(alias, cancellationToken).ConfigureAwait(false);
                return;
            }

            var create = await client.Indices.CreateAsync(request, cancellationToken).ConfigureAwait(false);
            // Another instance (the API or the worker) may have created it first: as good as creating it.
            if (!create.IsValidResponse && create.ElasticsearchServerError?.Error?.Type != "resource_already_exists_exception")
            {
                throw new SearchWriteException($"Creating search index for '{alias}' failed: {create.DebugInformation}");
            }

            LogCreated(logger, alias);
        }
        catch (Exception exception) when (exception is not SearchWriteException and not OperationCanceledException)
        {
            throw new SearchWriteException($"Elasticsearch could not be reached to create the index for '{alias}'.", exception);
        }
    }

    /// <summary>
    /// Sets <see cref="SearchOptions.NumberOfReplicas"/> on an existing index (a dynamic setting; the same value changes
    /// nothing), so a single-node index gets its replica once it moves to a cluster. A failure only logs: the index works
    /// with the replicas it has.
    /// </summary>
    private async Task ApplyReplicasAsync(string alias, CancellationToken cancellationToken)
    {
        var replicas = options.Value.NumberOfReplicas;
        var response = await client.Indices.PutSettingsAsync(
            new PutIndicesSettingsRequest(alias, new IndexSettings { NumberOfReplicas = replicas }),
            cancellationToken).ConfigureAwait(false);
        if (!response.IsValidResponse)
        {
            LogReplicasNotApplied(logger, replicas, alias, response.ElasticsearchServerError?.Error?.Reason ?? response.DebugInformation);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not set {NumberOfReplicas} replica(s) on search index {Alias}: {Reason}")]
    private static partial void LogReplicasNotApplied(ILogger logger, int numberOfReplicas, string alias, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Search index behind alias {Alias} is ready")]
    private static partial void LogCreated(ILogger logger, string alias);
}

/// <inheritdoc cref="ISearchDocumentStore"/>
public sealed class ElasticsearchDocumentStore(ElasticsearchClient client, SearchIndexManager indices) : ISearchDocumentStore
{
    public async Task<IndexWriteResult> IndexAsync<TDocument>(
        string indexAlias, string id, TDocument document, long version, bool waitForRefresh, CancellationToken cancellationToken)
        where TDocument : class
    {
        var alias = indexAlias;
        await indices.EnsureIndicesAsync(cancellationToken).ConfigureAwait(false);

        var request = new IndexRequest<TDocument>(document, alias, id)
        {
            Version = version,
            VersionType = VersionType.External,
            Refresh = waitForRefresh ? Refresh.WaitFor : null,
        };

        IndexResponse response;
        try
        {
            response = await client.IndexAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new SearchWriteException($"Elasticsearch could not be reached to index {alias}/{id}.", exception);
        }

        return Outcome(response, $"index {alias}/{id}");
    }

    public async Task<IndexWriteResult> DeleteAsync(string indexAlias, string id, long? version, bool waitForRefresh, CancellationToken cancellationToken)
    {
        var alias = indexAlias;
        await indices.EnsureIndicesAsync(cancellationToken).ConfigureAwait(false);

        var request = new DeleteRequest(alias, id) { Refresh = waitForRefresh ? Refresh.WaitFor : null };
        if (version is { } external)
        {
            request.Version = external;
            request.VersionType = VersionType.External;
        }

        DeleteResponse response;
        try
        {
            response = await client.DeleteAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new SearchWriteException($"Elasticsearch could not be reached to delete {alias}/{id}.", exception);
        }

        // Already gone (or never indexed) is the outcome a delete wants.
        if (response.ApiCallDetails.HttpStatusCode == 404)
        {
            return IndexWriteResult.Applied;
        }

        return Outcome(response, $"delete {alias}/{id}");
    }

    private static IndexWriteResult Outcome(ElasticsearchResponse response, string what)
    {
        if (response.IsValidResponse)
        {
            return IndexWriteResult.Applied;
        }

        // version_conflict_engine_exception: the index holds this version or a newer one.
        if (response.ApiCallDetails.HttpStatusCode == 409)
        {
            return IndexWriteResult.Stale;
        }

        throw new SearchWriteException($"Elasticsearch could not {what}: {response.ElasticsearchServerError?.Error?.Reason ?? response.ApiCallDetails.HttpStatusCode?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "no response"}");
    }
}
