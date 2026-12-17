using Elastic.Clients.Elasticsearch;
using Elastic.Clients.Elasticsearch.Core.Search;
using Elastic.Clients.Elasticsearch.QueryDsl;
using Microsoft.Extensions.Options;
using Screening.Application.UseCases.Sanctions.Repositories;
using Screening.Application.UseCases.Screenings.DTOs;
using Screening.Application.UseCases.Screenings.Repositories;

namespace Screening.Search.Elasticsearch.Infrastructure.Index;

/// <summary><see cref="IScreeningCheckSearch"/> over the <c>screening-checks</c> index (a CDC read model of <c>screening_checks</c>).</summary>
public sealed class ElasticsearchScreeningCheckSearch(ElasticsearchClient client, IOptions<SearchOptions> options) : IScreeningCheckSearch
{
    private static readonly string[] IdFields =
        ["id", "customerId", "transferId", "senderCustomerId", "recipientCustomerId", "matchedSanctionsEntryId"];

    public async Task<ScreeningCheckSearchResults> SearchAsync(
        string? query, string? outcome, DateTime? fromUtc, DateTime? toUtc, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        var request = BuildRequest(options.Value.ChecksAlias, query, outcome, fromUtc, toUtc, page, pageSize);

        SearchResponse<ScreeningCheckDocument> response;
        try
        {
            response = await client.SearchAsync<ScreeningCheckDocument>(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new SearchUnavailableException("The checks index could not be reached.", exception);
        }

        if (!response.IsValidResponse)
        {
            // No index yet: nothing has been replicated, so nothing matches.
            if (response.ApiCallDetails.HttpStatusCode == 404)
            {
                return new ScreeningCheckSearchResults(0, page, pageSize, []);
            }

            throw new SearchUnavailableException(
                $"The checks index answered {response.ApiCallDetails.HttpStatusCode}: {response.ElasticsearchServerError?.Error?.Reason}");
        }

        var items = response.Hits.Where(hit => hit.Source is not null).Select(hit => ToDto(hit.Source!)).ToList();
        return new ScreeningCheckSearchResults(response.Total, page, pageSize, items);
    }

    /// <summary>
    /// A query that is a GUID finds checks by any of their ids; any other text matches the screened name (fuzzy and by
    /// prefix) or the reason code. Outcome and time are unscored filters. No query: newest first.
    /// </summary>
    internal static SearchRequest<ScreeningCheckDocument> BuildRequest(
        string alias, string? query, string? outcome, DateTime? fromUtc, DateTime? toUtc, int page, int pageSize)
    {
        var filters = new List<Query>();
        if (outcome is not null)
        {
            filters.Add(new TermQuery { Field = "status", Value = outcome });
        }

        if (fromUtc.HasValue || toUtc.HasValue)
        {
            filters.Add(new DateRangeQuery { Field = "screenedOnUtc",
                Gte = fromUtc.HasValue ? DateMath.Anchored(DateTime.SpecifyKind(fromUtc.Value, DateTimeKind.Utc)) : null,
                Lte = toUtc.HasValue ? DateMath.Anchored(DateTime.SpecifyKind(toUtc.Value, DateTimeKind.Utc)) : null,
            });
        }

        Query? scored = null;
        if (query is not null)
        {
            scored = Guid.TryParse(query, out var id)
                ? new MultiMatchQuery { Query = id.ToString(), Fields = Fields.FromStrings(IdFields), Type = TextQueryType.BestFields }
                : new BoolQuery
                {
                    Should =
                    [
                        new MatchQuery { Field = "screenedName", Query = query, Fuzziness = new Fuzziness("AUTO"), Operator = Operator.And },
                        new MatchQuery { Field = "screenedName.prefix", Query = query, Operator = Operator.And },
                        new TermQuery { Field = "reasonCode", Value = query.ToLowerInvariant() },
                    ],
                    MinimumShouldMatch = 1,
                };
        }

        return new SearchRequest<ScreeningCheckDocument>(alias)
        {
            From = (page - 1) * pageSize,
            Size = pageSize,
            TrackTotalHits = new TrackHits(true),
            Query = new BoolQuery { Must = scored is null ? null : [scored], Filter = filters.Count == 0 ? null : filters },
            Sort = scored is null
                ? [new SortOptions { Field = new FieldSort { Field = "screenedOnUtc", Order = SortOrder.Desc } }, new SortOptions { Field = new FieldSort { Field = "id", Order = SortOrder.Desc } }]
                : [new SortOptions { Score = new ScoreSort { Order = SortOrder.Desc } }, new SortOptions { Field = new FieldSort { Field = "screenedOnUtc", Order = SortOrder.Desc } }],
        };
    }

    private static ScreeningCheckDto ToDto(ScreeningCheckDocument document) => new(
        Guid.Parse(document.Id),
        document.Kind ?? string.Empty,
        document.Status ?? string.Empty,
        document.ReasonCode,
        ParseId(document.CustomerId),
        ParseId(document.TransferId),
        ParseId(document.SenderCustomerId),
        ParseId(document.RecipientCustomerId),
        document.Amount,
        document.Currency,
        document.RequestedOnUtc ?? default,
        document.ScreenedOnUtc ?? default,
        ParseId(document.MatchedSanctionsEntryId),
        document.MatchScore);

    private static Guid? ParseId(string? value) => Guid.TryParse(value, out var id) ? id : null;
}
