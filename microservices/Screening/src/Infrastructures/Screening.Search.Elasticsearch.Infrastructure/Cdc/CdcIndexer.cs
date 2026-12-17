using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Screening.Search.Elasticsearch.Infrastructure.Index;

namespace Screening.Search.Elasticsearch.Infrastructure.Cdc;

/// <summary>
/// Applies one Debezium change to the search index of its table: <c>sanctions_entries</c> → <c>screening-sanctions</c>,
/// <c>screening_checks</c> → <c>screening-checks</c>. The document id is the row id and the version the change's LSN
/// (external versioning), so applying a change twice, or an older change after a newer one, leaves the newest state.
/// </summary>
/// <remarks>
/// Column names here are the tables' (snake_case, see the EF configurations): renaming a column needs a change here.
/// Sanctions writes wait for the index refresh, so once a change is applied it is visible to matching and to the
/// readiness fingerprint at once.
/// </remarks>
public sealed partial class CdcIndexer(
    ISearchDocumentStore store,
    IOptions<SearchOptions> searchOptions,
    IOptions<CdcOptions> cdcOptions,
    ILogger<CdcIndexer> logger)
{
    /// <summary>Applies the change read from <paramref name="topic"/>.</summary>
    /// <exception cref="CdcFormatException">The change cannot be read (skip it).</exception>
    /// <exception cref="SearchWriteException">Elasticsearch failed (retry it).</exception>
    public Task<IndexWriteResult> ApplyAsync(string topic, CdcChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        var cdc = cdcOptions.Value;
        if (string.Equals(topic, cdc.SanctionsTopic, StringComparison.Ordinal))
        {
            return ApplyAsync(searchOptions.Value.SanctionsAlias, change, ToSanctionsDocument, waitForRefresh: true, cancellationToken);
        }

        if (string.Equals(topic, cdc.ChecksTopic, StringComparison.Ordinal))
        {
            return ApplyAsync(searchOptions.Value.ChecksAlias, change, ToCheckDocument, waitForRefresh: false, cancellationToken);
        }

        throw new CdcFormatException($"Topic '{topic}' is not one the indexer reads.");
    }

    private async Task<IndexWriteResult> ApplyAsync<TDocument>(
        string alias, CdcChange change, Func<CdcChange, TDocument> toDocument, bool waitForRefresh, CancellationToken cancellationToken)
        where TDocument : class
    {
        var result = change.Operation switch
        {
            CdcOperation.Upsert => await store.IndexAsync(alias, change.Id, toDocument(change), change.Version!.Value, waitForRefresh, cancellationToken)
                .ConfigureAwait(false),
            CdcOperation.Delete => await store.DeleteAsync(alias, change.Id, change.Version, waitForRefresh, cancellationToken)
                .ConfigureAwait(false),
            // The tombstone follows the versioned delete; deleting again is harmless (ids are never reused).
            _ => await store.DeleteAsync(alias, change.Id, version: null, waitForRefresh, cancellationToken).ConfigureAwait(false),
        };

        if (result == IndexWriteResult.Stale)
        {
            LogStale(logger, alias, change.Id, change.Version);
        }

        return result;
    }

    internal static SanctionsDocument ToSanctionsDocument(CdcChange change)
    {
        var row = change.Row ?? throw new CdcFormatException("An upsert needs the row.");
        return new SanctionsDocument
        {
            Id = change.Id,
            FullName = CdcColumns.RequiredString(row, "full_name"),
            Aliases = CdcColumns.Strings(row, "aliases"),
            NormalisedName = CdcColumns.String(row, "normalised_name"),
            ListSource = CdcColumns.String(row, "list_source"),
            Program = CdcColumns.String(row, "program"),
            IsActive = CdcColumns.Bool(row, "is_active"),
            AddedOnUtc = CdcColumns.Time(row, "added_on_utc"),
            UpdatedOnUtc = CdcColumns.Time(row, "updated_on_utc"),
            RemovedOnUtc = CdcColumns.Time(row, "removed_on_utc"),
            Version = CdcColumns.Long(row, "version") ?? throw new CdcFormatException("Column \"version\" is missing."),
        };
    }

    internal static ScreeningCheckDocument ToCheckDocument(CdcChange change)
    {
        var row = change.Row ?? throw new CdcFormatException("An upsert needs the row.");
        return new ScreeningCheckDocument
        {
            Id = change.Id,
            Kind = CdcColumns.String(row, "kind"),
            Status = CdcColumns.String(row, "status"),
            ReasonCode = CdcColumns.String(row, "reason_code"),
            CustomerId = CdcColumns.String(row, "customer_id"),
            ScreenedName = CdcColumns.String(row, "screened_name"),
            NameErasedOnUtc = CdcColumns.Time(row, "name_erased_on_utc"),
            TransferId = CdcColumns.String(row, "transfer_id"),
            SenderCustomerId = CdcColumns.String(row, "sender_customer_id"),
            RecipientCustomerId = CdcColumns.String(row, "recipient_customer_id"),
            Amount = CdcColumns.Long(row, "amount"),
            Currency = CdcColumns.String(row, "currency"),
            RequestedOnUtc = CdcColumns.Time(row, "requested_on_utc"),
            ScreenedOnUtc = CdcColumns.Time(row, "screened_on_utc"),
            MatchedSanctionsEntryId = CdcColumns.String(row, "matched_sanctions_entry_id"),
            MatchScore = CdcColumns.Double(row, "match_score"),
        };
    }

    [LoggerMessage(Level = LogLevel.Debug,
        Message = "Change of {Alias}/{Id} at LSN {Version} is not newer than the indexed document; skipped (redelivery or reordering)")]
    private static partial void LogStale(ILogger logger, string alias, string id, long? version);
}
