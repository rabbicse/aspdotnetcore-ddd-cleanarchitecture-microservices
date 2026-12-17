using Elastic.Clients.Elasticsearch;
using Elastic.Clients.Elasticsearch.Aggregations;
using Elastic.Clients.Elasticsearch.Core.Search;
using Elastic.Clients.Elasticsearch.QueryDsl;
using Microsoft.Extensions.Options;
using Screening.Application.UseCases.Sanctions.DTOs;
using Screening.Application.UseCases.Sanctions.Repositories;
using Screening.Domain.Sanctions;
using Screening.Domain.ScreeningChecks;

namespace Screening.Search.Elasticsearch.Infrastructure.Index;

/// <summary>
/// <see cref="ISanctionsMatcher"/> over the <c>screening-sanctions</c> index: fuzzy candidate retrieval for customer
/// screening and the operators' lookup, and the index's fingerprint for the readiness check.
/// </summary>
public sealed class ElasticsearchSanctionsMatcher(
    ElasticsearchClient client,
    IOptions<SearchOptions> options) : ISanctionsMatcher
{
    private const string VersionSum = "version_sum";

    private string Alias => options.Value.SanctionsAlias;

    public async Task<IReadOnlyList<SanctionsCandidate>> FindCandidatesAsync(ScreenedName name, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(name);

        var response = await SearchAsync(BuildCandidateQuery(Alias, name.Value, activeOnly: true, options.Value.CandidateLimit), cancellationToken)
            .ConfigureAwait(false);
        return [.. response.Hits.Where(hit => hit.Source is not null).Select(hit => ToCandidate(hit.Source!))];
    }

    public async Task<SanctionsSearchResults> SearchAsync(string query, bool includeRemoved, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);

        var request = BuildCandidateQuery(Alias, query, activeOnly: !includeRemoved, limit);
        request.TrackTotalHits = new TrackHits(true);
        var response = await SearchAsync(request, cancellationToken).ConfigureAwait(false);
        var hits = response.Hits
            .Where(hit => hit.Source is not null)
            .Select(hit => new SanctionsSearchHit(ToDto(hit.Source!), hit.Score))
            .ToList();
        return new SanctionsSearchResults(response.Total, hits);
    }

    public async Task<SanctionsListChecksum> GetChecksumAsync(CancellationToken cancellationToken = default)
    {
        var request = new SearchRequest<SanctionsDocument>(Alias)
        {
            Size = 0,
            TrackTotalHits = new TrackHits(true),
            Aggregations = new Dictionary<string, Aggregation> { { VersionSum, new SumAggregation { Field = "version" } } },
        };

        var response = await SearchAsync(request, cancellationToken).ConfigureAwait(false);
        var sum = response.Aggregations?.GetSum(VersionSum)?.Value ?? 0;
        return new SanctionsListChecksum(response.Total, (long)Math.Round(sum));
    }

    /// <summary>
    /// Recall, not a decision: active entries whose full name or an alias shares a word with the name, allowing typos
    /// (<c>fuzziness: AUTO</c>, accents and case folded by the analyzer), best first. <see cref="SanctionsMatchRule"/>
    /// decides among them, so a loose query here can only add candidates, never flag anyone by itself.
    /// </summary>
    internal static SearchRequest<SanctionsDocument> BuildCandidateQuery(string alias, string text, bool activeOnly, int size)
    {
        var fuzzy = new MultiMatchQuery
        {
            Query = text,
            Fields = Fields.FromStrings(["fullName^2", "aliases"]),
            Type = TextQueryType.BestFields,
            Fuzziness = new Fuzziness("AUTO"),
            PrefixLength = 0,
            Operator = Operator.Or,
        };

        var prefix = new MultiMatchQuery
        {
            Query = text,
            Fields = Fields.FromStrings(["fullName.prefix", "aliases.prefix"]),
            Type = TextQueryType.BestFields,
            Operator = Operator.And,
        };

        return new SearchRequest<SanctionsDocument>(alias)
        {
            Size = size,
            Query = new BoolQuery
            {
                Should = [fuzzy, prefix],
                MinimumShouldMatch = 1,
                Filter = activeOnly ? [new TermQuery { Field = "isActive", Value = true }] : null,
            },
            Sort = [new SortOptions { Score = new ScoreSort { Order = SortOrder.Desc } }, new SortOptions { Field = new FieldSort { Field = "id", Order = SortOrder.Asc } }],
        };
    }

    private async Task<SearchResponse<SanctionsDocument>> SearchAsync(SearchRequest<SanctionsDocument> request, CancellationToken cancellationToken)
    {
        SearchResponse<SanctionsDocument> response;
        try
        {
            response = await client.SearchAsync<SanctionsDocument>(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new SearchUnavailableException("The sanctions index could not be reached.", exception);
        }

        if (response.IsValidResponse)
        {
            return response;
        }

        // A missing index is not "no match": the snapshot has not been indexed, so nothing may be decided yet.
        throw new SearchUnavailableException(
            $"The sanctions index answered {response.ApiCallDetails.HttpStatusCode}: {response.ElasticsearchServerError?.Error?.Reason}");
    }

    private static SanctionsCandidate ToCandidate(SanctionsDocument document) =>
        new(Guid.Parse(document.Id), document.FullName, document.Aliases);

    private static SanctionsEntryDto ToDto(SanctionsDocument document) => new(
        Guid.Parse(document.Id),
        document.FullName,
        document.Aliases,
        document.ListSource ?? string.Empty,
        document.Program,
        document.IsActive,
        document.AddedOnUtc ?? default,
        document.UpdatedOnUtc ?? default,
        document.RemovedOnUtc,
        document.Version);
}
