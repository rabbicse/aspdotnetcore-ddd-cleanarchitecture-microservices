using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Screening.Search.Elasticsearch.Infrastructure;
using Screening.Search.Elasticsearch.Infrastructure.Cdc;
using Screening.Search.Elasticsearch.Infrastructure.Index;

namespace Screening.Infrastructure.UnitTests;

/// <summary>
/// The CDC indexer's idempotency: Debezium messages parsed, and applied with the LSN as external version, so a
/// redelivered or out-of-order change never overwrites newer data. The index is an in-memory stand-in with
/// Elasticsearch's external-versioning rule (write only if the version is greater).
/// </summary>
public class CdcIndexerTests
{
    private const string SanctionsTopic = "screening.cdc.sanctions_entries";
    private const string ChecksTopic = "screening.cdc.screening_checks";
    private const string Id = "0193d5a0-0000-7000-8000-000000000001";

    private readonly VersionedIndex _index = new();

    private CdcIndexer Indexer() => new(
        _index, Options.Create(new SearchOptions()), Options.Create(new CdcOptions()), NullLogger<CdcIndexer>.Instance);

    private static CdcChange Change(string value) => CdcChange.Parse(
        Encoding.UTF8.GetBytes($$"""{"id":"{{Id}}"}"""), Encoding.UTF8.GetBytes(value), valueIsNull: false);

    private static CdcChange Sanctions(long lsn, string fullName, long version, bool active = true, string op = "u") => Change($$"""
        {"id":"{{Id}}","full_name":"{{fullName}}","normalised_name":"x","aliases":["Ivan S. Alias"],"list_source":"DEMO",
         "program":"DEMO-FICTIONAL","is_active":{{(active ? "true" : "false")}},"added_on_utc":"2026-12-17T00:00:00Z",
         "updated_on_utc":"2026-12-17T10:00:00.123456Z","removed_on_utc":null,"version":{{version}},
         "__op":"{{op}}","__lsn":{{lsn}},"__source_ts_ms":1766000000000,"__deleted":"false"}
        """);

    [Fact]
    public void A_debezium_message_is_read_with_its_lsn_as_version()
    {
        var change = Sanctions(lsn: 42, "Ivan Sanctioned", version: 1, op: "r");

        Assert.Equal(Id, change.Id);
        Assert.Equal(CdcOperation.Upsert, change.Operation);
        Assert.Equal(42, change.Version);

        var document = CdcIndexer.ToSanctionsDocument(change);
        Assert.Equal("Ivan Sanctioned", document.FullName);
        Assert.Equal(["Ivan S. Alias"], document.Aliases);
        Assert.True(document.IsActive);
        Assert.Equal(new DateTime(2026, 12, 17, 10, 0, 0, 123, DateTimeKind.Utc).AddTicks(4560), document.UpdatedOnUtc);
        Assert.Equal(1, document.Version);
    }

    [Fact]
    public async Task A_redelivered_change_is_stale_and_changes_nothing()
    {
        var change = Sanctions(lsn: 100, "Ivan Sanctioned", version: 2);

        Assert.Equal(IndexWriteResult.Applied, await Indexer().ApplyAsync(SanctionsTopic, change, CancellationToken.None));
        Assert.Equal(IndexWriteResult.Stale, await Indexer().ApplyAsync(SanctionsTopic, change, CancellationToken.None));

        Assert.Equal(100, _index.Documents[("screening-sanctions", Id)].Version);
    }

    [Fact]
    public async Task An_older_change_after_a_newer_one_never_overwrites_it()
    {
        await Indexer().ApplyAsync(SanctionsTopic, Sanctions(lsn: 200, "Ivan Sanctioned", version: 3, active: false), CancellationToken.None);

        var outcome = await Indexer().ApplyAsync(SanctionsTopic, Sanctions(lsn: 150, "Ivan Old Name", version: 2), CancellationToken.None);

        Assert.Equal(IndexWriteResult.Stale, outcome);
        var stored = (SanctionsDocument)_index.Documents[("screening-sanctions", Id)].Document!;
        Assert.Equal("Ivan Sanctioned", stored.FullName);
        Assert.False(stored.IsActive);
        Assert.Equal(3, stored.Version);
    }

    [Fact]
    public async Task A_versioned_delete_removes_only_older_data_and_a_tombstone_always_removes()
    {
        await Indexer().ApplyAsync(SanctionsTopic, Sanctions(lsn: 300, "Ivan Sanctioned", version: 1), CancellationToken.None);

        var oldDelete = Change($$"""{"id":"{{Id}}","__op":"d","__lsn":250,"__deleted":"true"}""");
        Assert.Equal(CdcOperation.Delete, oldDelete.Operation);
        Assert.Equal(IndexWriteResult.Stale, await Indexer().ApplyAsync(SanctionsTopic, oldDelete, CancellationToken.None));
        Assert.True(_index.Documents.ContainsKey(("screening-sanctions", Id)));

        var delete = Change($$"""{"id":"{{Id}}","__op":"d","__lsn":350,"__deleted":"true"}""");
        Assert.Equal(IndexWriteResult.Applied, await Indexer().ApplyAsync(SanctionsTopic, delete, CancellationToken.None));
        Assert.False(_index.Documents[("screening-sanctions", Id)].Exists);

        var tombstone = CdcChange.Parse(Encoding.UTF8.GetBytes($$"""{"id":"{{Id}}"}"""), [], valueIsNull: true);
        Assert.Equal(CdcOperation.Tombstone, tombstone.Operation);
        Assert.Null(tombstone.Version);
        Assert.Equal(IndexWriteResult.Applied, await Indexer().ApplyAsync(SanctionsTopic, tombstone, CancellationToken.None));
    }

    [Fact]
    public async Task A_check_row_becomes_a_check_document_and_its_name_erasure_follows()
    {
        const string row = """
            {"id":"0193d5a0-0000-7000-8000-0000000000aa","kind":"Customer","status":"Flagged","reason_code":"sanctions-match",
             "customer_id":"0193d5a0-0000-7000-8000-0000000000bb","screened_name":"ivan sanctioned","name_erased_on_utc":null,
             "transfer_id":null,"amount":null,"currency":null,"source_event_id":"0193d5a0-0000-7000-8000-0000000000cc",
             "requested_on_utc":"2026-12-17T09:00:00Z","screened_on_utc":"2026-12-17T09:00:01Z",
             "matched_sanctions_entry_id":"0193d5a0-0000-7000-8000-000000000001","match_score":0.95,"__op":"c","__lsn":500}
            """;
        var created = CdcChange.Parse(Encoding.UTF8.GetBytes("""{"id":"0193d5a0-0000-7000-8000-0000000000aa"}"""), Encoding.UTF8.GetBytes(row), false);
        await Indexer().ApplyAsync(ChecksTopic, created, CancellationToken.None);

        var erased = CdcChange.Parse(
            Encoding.UTF8.GetBytes("""{"id":"0193d5a0-0000-7000-8000-0000000000aa"}"""),
            Encoding.UTF8.GetBytes(row.Replace("\"ivan sanctioned\"", "null", StringComparison.Ordinal).Replace("\"__lsn\":500", "\"__lsn\":900", StringComparison.Ordinal)),
            false);
        await Indexer().ApplyAsync(ChecksTopic, erased, CancellationToken.None);

        var stored = (ScreeningCheckDocument)_index.Documents[("screening-checks", "0193d5a0-0000-7000-8000-0000000000aa")].Document!;
        Assert.Null(stored.ScreenedName);
        Assert.Equal("Flagged", stored.Status);
        Assert.Equal(0.95, stored.MatchScore);
        Assert.Equal("0193d5a0-0000-7000-8000-000000000001", stored.MatchedSanctionsEntryId);
        Assert.DoesNotContain("ivan", stored.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"id":"x","full_name":"A B"}""")] // no __lsn: the connector is misconfigured
    [InlineData("[1,2]")]
    public void Unreadable_messages_are_format_errors(string value)
    {
        Assert.Throws<CdcFormatException>(() => Change(value));
    }

    [Fact]
    public async Task A_topic_the_indexer_does_not_read_is_a_format_error()
    {
        await Assert.ThrowsAsync<CdcFormatException>(
            () => Indexer().ApplyAsync("screening.cdc.outbox_messages", Sanctions(1, "A B", 1), CancellationToken.None));
    }

    /// <summary>Elasticsearch's external versioning in memory: a write lands only with a greater version.</summary>
    private sealed class VersionedIndex : ISearchDocumentStore
    {
        public Dictionary<(string Alias, string Id), (long Version, object? Document, bool Exists)> Documents { get; } = [];

        public Task<IndexWriteResult> IndexAsync<TDocument>(
            string indexAlias, string id, TDocument document, long version, bool waitForRefresh, CancellationToken cancellationToken)
            where TDocument : class => Task.FromResult(Write(indexAlias, id, version, document, exists: true));

        public Task<IndexWriteResult> DeleteAsync(string indexAlias, string id, long? version, bool waitForRefresh, CancellationToken cancellationToken)
        {
            if (version is null)
            {
                Documents.Remove((indexAlias, id));
                return Task.FromResult(IndexWriteResult.Applied);
            }

            return Task.FromResult(Write(indexAlias, id, version.Value, document: null, exists: false));
        }

        private IndexWriteResult Write(string alias, string id, long version, object? document, bool exists)
        {
            if (Documents.TryGetValue((alias, id), out var current) && current.Version >= version)
            {
                return IndexWriteResult.Stale;
            }

            Documents[(alias, id)] = (version, document, exists);
            return IndexWriteResult.Applied;
        }
    }
}
