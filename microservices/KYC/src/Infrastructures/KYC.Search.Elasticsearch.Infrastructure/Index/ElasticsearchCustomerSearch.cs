using Elastic.Clients.Elasticsearch;
using Elastic.Clients.Elasticsearch.Core.Search;
using Elastic.Clients.Elasticsearch.IndexManagement;
using Elastic.Clients.Elasticsearch.QueryDsl;
using Elastic.Transport.Products.Elasticsearch;
using KYC.Application.UseCases.Customers.DTOs;
using KYC.Application.UseCases.Customers.Repositories;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KYC.Search.Elasticsearch.Infrastructure.Index;

/// <summary>
/// The customer search index on Elasticsearch: <see cref="ICustomerSearch"/> for the query side,
/// <see cref="ICustomerSearchIndex"/> for the projection. All requests go through the alias.
/// </summary>
public sealed class ElasticsearchCustomerSearch(
    ElasticsearchClient client,
    IOptions<SearchOptions> options,
    ILogger<ElasticsearchCustomerSearch> logger)
    : ICustomerSearch, ICustomerSearchIndex, IDisposable
{
    private static readonly string[] HighlightedFields = ["fullName", "firstName", "lastName"];

    private readonly SearchOptions _options = options.Value;
    private readonly SemaphoreSlim _ensureLock = new(1, 1);
    private volatile bool _indexReady;

    private string Alias => _options.IndexAlias;

    public void Dispose() => _ensureLock.Dispose();

    public async Task EnsureIndexAsync(CancellationToken cancellationToken)
    {
        if (_indexReady)
        {
            return;
        }

        await _ensureLock.WaitAsync(cancellationToken);
        try
        {
            if (_indexReady)
            {
                return;
            }

            // The alias (or an index of that name) already exists: someone created it, maybe a newer version.
            var exists = await client.Indices.ExistsAsync(Alias, cancellationToken);
            if (exists.Exists)
            {
                await ApplyReplicasAsync(cancellationToken);
            }
            else
            {
                var create = await client.Indices.CreateAsync(
                    CustomerIndexDefinition.Create(_options.IndexName, Alias, _options.NumberOfReplicas), cancellationToken);

                // Another instance may have won the race; that is as good as creating it.
                if (!create.IsValidResponse && !IsAlreadyExists(create))
                {
                    throw Failure($"create index '{_options.IndexName}'", create);
                }

                logger.LogInformation(
                    "Search index {IndexName} is ready behind alias {IndexAlias}", _options.IndexName, Alias);
            }

            _indexReady = true;
        }
        finally
        {
            _ensureLock.Release();
        }
    }

    /// <summary>
    /// Sets <see cref="SearchOptions.NumberOfReplicas"/> on the existing index (a dynamic setting; the same value changes
    /// nothing), so a single-node index gets its replica once it moves to a cluster. A failure only logs: the index works
    /// with the replicas it has.
    /// </summary>
    private async Task ApplyReplicasAsync(CancellationToken cancellationToken)
    {
        var response = await client.Indices.PutSettingsAsync(
            new PutIndicesSettingsRequest(Alias, new IndexSettings { NumberOfReplicas = _options.NumberOfReplicas }),
            cancellationToken);
        if (!response.IsValidResponse)
        {
            logger.LogWarning(
                "Could not set {NumberOfReplicas} replica(s) on search index {IndexAlias}: {Reason}",
                _options.NumberOfReplicas, Alias, Describe(response));
        }
    }

    public async Task UpsertAsync(CustomerSearchDocument document, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        await EnsureIndexAsync(cancellationToken);

        var response = await client.IndexAsync(document, Alias, document.Id, cancellationToken);
        if (!response.IsValidResponse)
        {
            throw Failure($"index customer {document.Id}", response);
        }
    }

    public async Task<bool> UpdateStatusAsync(Guid id, string status, DateTime updatedOn, CancellationToken cancellationToken)
    {
        await EnsureIndexAsync(cancellationToken);

        var request = new UpdateRequest<CustomerSearchDocument, object>(Alias, id.ToString())
        {
            Doc = new Dictionary<string, object> { ["status"] = status, ["updatedOn"] = updatedOn },
            RetryOnConflict = 3
        };

        var response = await client.UpdateAsync(request, cancellationToken);
        if (response.ApiCallDetails.HttpStatusCode == 404)
        {
            return false;
        }

        if (!response.IsValidResponse)
        {
            throw Failure($"update the status of customer {id}", response);
        }

        return true;
    }

    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        await EnsureIndexAsync(cancellationToken);

        var response = await client.DeleteAsync(new DeleteRequest(Alias, id.ToString()), cancellationToken);

        // Already gone (or never indexed) is the outcome we want.
        if (!response.IsValidResponse && response.ApiCallDetails.HttpStatusCode != 404)
        {
            throw Failure($"delete customer {id}", response);
        }
    }

    public async Task<CustomerSearchResults> SearchAsync(
        string query, string? status, int page, int pageSize, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);

        var request = BuildSearchRequest(Alias, query, status, page, pageSize);

        SearchResponse<CustomerSearchDocument> response;
        try
        {
            response = await client.SearchAsync<CustomerSearchDocument>(request, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new CustomerSearchUnavailableException("The search engine could not be reached.", ex);
        }

        if (!response.IsValidResponse)
        {
            // The index does not exist yet: nothing has been projected, so nothing matches.
            if (response.ApiCallDetails.HttpStatusCode == 404)
            {
                return CustomerSearchResults.Empty(page, pageSize);
            }

            throw new CustomerSearchUnavailableException(
                $"Search failed: {Describe(response)}", response.ApiCallDetails.OriginalException!);
        }

        var hits = response.Hits
            .Where(hit => hit.Source is not null)
            .Select(hit => new CustomerSearchHit(
                Guid.Parse(hit.Source!.Id),
                hit.Source.FullName,
                hit.Source.Status,
                hit.Score,
                hit.Highlight?.Values.SelectMany(fragments => fragments).Distinct().ToList() ?? []))
            .ToList();

        return new CustomerSearchResults(response.Total, page, pageSize, hits);
    }

    /// <summary>
    /// Names match fuzzily (typos, <c>fuzziness: AUTO</c>) or by prefix (the edge n-gram <c>.autocomplete</c> subfields,
    /// so "lov" finds "Lovelace"). The optional status is an exact, unscored filter.
    /// </summary>
    internal static SearchRequest<CustomerSearchDocument> BuildSearchRequest(
        string alias, string query, string? status, int page, int pageSize)
    {
        var fullText = new MultiMatchQuery
        {
            Query = query,
            Fields = Fields.FromStrings(["fullName^3", "firstName^2", "lastName^2"]),
            Type = TextQueryType.BestFields,
            Fuzziness = new Fuzziness("AUTO"),
            PrefixLength = 1
        };

        var prefix = new MultiMatchQuery
        {
            Query = query,
            Fields = Fields.FromStrings(["fullName.autocomplete", "firstName.autocomplete", "lastName.autocomplete"]),
            Type = TextQueryType.BestFields,
            Operator = Operator.And
        };

        var boolQuery = new BoolQuery
        {
            Should = [fullText, prefix],
            MinimumShouldMatch = 1,
            Filter = status is null ? null : [new TermQuery { Field = "status", Value = status }]
        };

        return new SearchRequest<CustomerSearchDocument>(alias)
        {
            From = (page - 1) * pageSize,
            Size = pageSize,
            TrackTotalHits = new TrackHits(true),
            Query = boolQuery,
            Highlight = new Highlight
            {
                Fields = HighlightedFields.ToDictionary(field => (Field)field, _ => new HighlightField())
            }
        };
    }

    private static bool IsAlreadyExists(ElasticsearchResponse response) =>
        response.ElasticsearchServerError?.Error?.Type is "resource_already_exists_exception" or "invalid_alias_name_exception";

    private static string Describe(ElasticsearchResponse response) =>
        response.ElasticsearchServerError?.Error?.Reason
        ?? response.ApiCallDetails.OriginalException?.Message
        ?? $"HTTP {response.ApiCallDetails.HttpStatusCode}";

    private static InvalidOperationException Failure(string operation, ElasticsearchResponse response) =>
        new($"Elasticsearch could not {operation}: {Describe(response)}", response.ApiCallDetails.OriginalException);
}
