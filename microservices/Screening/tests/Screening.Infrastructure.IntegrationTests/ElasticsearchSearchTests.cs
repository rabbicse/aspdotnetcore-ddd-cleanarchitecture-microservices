using System.Text;
using Elastic.Clients.Elasticsearch;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Screening.Application.UseCases.Sanctions.DTOs;
using Screening.Domain.Sanctions;
using Screening.Domain.ScreeningChecks;
using Screening.Search.Elasticsearch.Infrastructure;
using Screening.Search.Elasticsearch.Infrastructure.Cdc;
using Screening.Search.Elasticsearch.Infrastructure.Index;

namespace Screening.Infrastructure.IntegrationTests;

/// <summary>
/// The search read model on a real Elasticsearch 8.15: the CDC indexer's versioned writes (redelivery, reordering,
/// deletes), candidate retrieval for every demo case and near-miss (decided by the domain rule, as in production), the
/// index fingerprint, the admin lookup and the checks search.
/// </summary>
[Trait("Category", "Integration")]
public sealed class ElasticsearchSearchTests(ElasticsearchFixture fixture) : IClassFixture<ElasticsearchFixture>, IDisposable
{
    private const string SanctionsTopic = "screening.cdc.sanctions_entries";
    private const string ChecksTopic = "screening.cdc.screening_checks";

    // Fresh aliases per test keep the tests independent while sharing one container.
    private readonly SearchOptions _options = new()
    {
        SanctionsAlias = $"sanctions-{Guid.NewGuid():N}",
        ChecksAlias = $"checks-{Guid.NewGuid():N}",
    };

    private ElasticsearchClient? _client;
    private SearchIndexManager? _indices;
    private long _lsn = 1_000;

    private ElasticsearchClient Client => _client ??= fixture.CreateClient();

    private SearchIndexManager Indices => _indices ??= new SearchIndexManager(Client, Options.Create(_options), NullLogger<SearchIndexManager>.Instance);

    private CdcIndexer Indexer => new(
        new ElasticsearchDocumentStore(Client, Indices), Options.Create(_options), Options.Create(new CdcOptions()), NullLogger<CdcIndexer>.Instance);

    private ElasticsearchSanctionsMatcher Matcher => new(Client, Options.Create(_options));

    public void Dispose() => _indices?.Dispose();

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    private static CdcChange EntryChange(Guid id, string fullName, string[] aliases, long version, long lsn, bool active = true) =>
        CdcChange.Parse(Utf8($$"""{"id":"{{id}}"}"""), Utf8($$"""
            {"id":"{{id}}","full_name":"{{fullName}}","normalised_name":"{{ScreenedName.Normalise(fullName)}}",
             "aliases":[{{string.Join(",", aliases.Select(alias => $"\"{alias}\""))}}],"list_source":"DEMO","program":"DEMO-FICTIONAL",
             "is_active":{{(active ? "true" : "false")}},"added_on_utc":"2026-12-17T00:00:00Z","updated_on_utc":"2026-12-17T00:00:00Z",
             "removed_on_utc":null,"version":{{version}},"__op":"r","__lsn":{{lsn}},"__deleted":"false"}
            """), valueIsNull: false);

    /// <summary>The demo list as Debezium's snapshot would deliver it.</summary>
    private async Task IndexDemoListAsync()
    {
        foreach (var candidate in DemoSanctions.Candidates)
        {
            await Indexer.ApplyAsync(SanctionsTopic, EntryChange(candidate.EntryId, candidate.FullName, [.. candidate.Aliases], 1, ++_lsn), CancellationToken.None);
        }
    }

    private async Task<SanctionsMatch?> ScreenAsync(string fullName)
    {
        var name = ScreenedName.Parse(fullName);
        return SanctionsMatchRule.BestMatch(name, await Matcher.FindCandidatesAsync(name));
    }

    [Theory]
    [InlineData("Ivan Sanctioned", 1.0)]
    [InlineData("ivan SANCTIONED", 1.0)]
    [InlineData("Sanctioned, Ivan", 1.0)]
    [InlineData("Ivan Petrov Sanctioned", 1.0)]
    [InlineData("Ívan Sánctioned", 1.0)]
    [InlineData("Olga Embargo", 1.0)]
    [InlineData("Boris Blacklist", 1.0)]
    [InlineData("Mallory Watchlist", 1.0)]
    [InlineData("Victor Frozen Assets", 1.0)]
    [InlineData("victor frozen-assets", 1.0)]
    [InlineData("Viktor Frozenassets", 1.0)]   // the alias
    [InlineData("Ivan Sanctionned", 0.95)]     // one typo in a long word
    [InlineData("Ivan Sanctoined", 0.95)]
    [InlineData("Malory Watchlist", 0.9286)]
    [InlineData("Olga Embarg", 0.9286)]
    public async Task The_index_offers_the_entry_and_the_rule_flags_it(string fullName, double score)
    {
        await IndexDemoListAsync();

        var match = await ScreenAsync(fullName);

        Assert.NotNull(match);
        Assert.Equal(score, Math.Round(match.Score, 4));
    }

    [Theory]
    [InlineData("Rahim Uddin")]
    [InlineData("Ivan Sanction")]
    [InlineData("Ivana Sanctioned")]
    [InlineData("Olga Embargoed")]
    [InlineData("Doris Blacklist")]
    [InlineData("Malory Watchlst")]
    [InlineData("Victor Frozen")]
    [InlineData("Ivan")]
    public async Task Near_misses_are_not_flagged(string fullName)
    {
        await IndexDemoListAsync();

        Assert.Null(await ScreenAsync(fullName));
    }

    [Fact]
    public async Task A_removed_entry_is_no_longer_a_candidate_but_still_counts_in_the_fingerprint()
    {
        await IndexDemoListAsync();
        Assert.Equal(new SanctionsListChecksum(5, 5), await Matcher.GetChecksumAsync());

        await Indexer.ApplyAsync(SanctionsTopic, EntryChange(DemoSanctions.OlgaEmbargo, "Olga Embargo", [], 2, ++_lsn, active: false), CancellationToken.None);

        Assert.Null(await ScreenAsync("Olga Embargo"));
        Assert.Equal(new SanctionsListChecksum(5, 6), await Matcher.GetChecksumAsync());
    }

    [Fact]
    public async Task Redelivered_and_out_of_order_changes_never_overwrite_newer_data()
    {
        var id = Guid.CreateVersion7();
        var v1 = EntryChange(id, "Anna Watchlist", [], 1, lsn: 2_000);
        var v2 = EntryChange(id, "Anna Watchlist", ["Anne Watchlist"], 2, lsn: 2_100);
        var v3 = EntryChange(id, "Anna Watchlist", [], 3, lsn: 2_200, active: false);

        Assert.Equal(IndexWriteResult.Applied, await Indexer.ApplyAsync(SanctionsTopic, v1, CancellationToken.None));
        Assert.Equal(IndexWriteResult.Applied, await Indexer.ApplyAsync(SanctionsTopic, v3, CancellationToken.None));
        Assert.Equal(IndexWriteResult.Stale, await Indexer.ApplyAsync(SanctionsTopic, v2, CancellationToken.None)); // late
        Assert.Equal(IndexWriteResult.Stale, await Indexer.ApplyAsync(SanctionsTopic, v3, CancellationToken.None)); // redelivered
        Assert.Equal(IndexWriteResult.Stale, await Indexer.ApplyAsync(SanctionsTopic, v1, CancellationToken.None)); // replayed

        var stored = await Client.GetAsync<SanctionsDocument>(_options.SanctionsAlias, id.ToString());
        Assert.Equal(2_200, stored.Version);
        Assert.False(stored.Source!.IsActive);
        Assert.Equal(3, stored.Source.Version);
        Assert.Empty(stored.Source.Aliases);
    }

    [Fact]
    public async Task A_versioned_delete_and_a_tombstone_remove_the_document()
    {
        var id = Guid.CreateVersion7();
        await Indexer.ApplyAsync(SanctionsTopic, EntryChange(id, "Anna Watchlist", [], 1, lsn: 3_000), CancellationToken.None);

        var stale = CdcChange.Parse(Utf8($$"""{"id":"{{id}}"}"""), Utf8($$"""{"id":"{{id}}","__op":"d","__lsn":2999,"__deleted":"true"}"""), false);
        Assert.Equal(IndexWriteResult.Stale, await Indexer.ApplyAsync(SanctionsTopic, stale, CancellationToken.None));
        Assert.True((await Client.GetAsync<SanctionsDocument>(_options.SanctionsAlias, id.ToString())).Found);

        var delete = CdcChange.Parse(Utf8($$"""{"id":"{{id}}"}"""), Utf8($$"""{"id":"{{id}}","__op":"d","__lsn":3001,"__deleted":"true"}"""), false);
        Assert.Equal(IndexWriteResult.Applied, await Indexer.ApplyAsync(SanctionsTopic, delete, CancellationToken.None));
        var tombstone = CdcChange.Parse(Utf8($$"""{"id":"{{id}}"}"""), [], valueIsNull: true);
        Assert.Equal(IndexWriteResult.Applied, await Indexer.ApplyAsync(SanctionsTopic, tombstone, CancellationToken.None));

        Assert.False((await Client.GetAsync<SanctionsDocument>(_options.SanctionsAlias, id.ToString())).Found);
    }

    [Fact]
    public async Task The_admin_lookup_is_fuzzy_and_by_prefix()
    {
        await IndexDemoListAsync();

        var typo = await Matcher.SearchAsync("Embrago", includeRemoved: false, limit: 10);
        var prefix = await Matcher.SearchAsync("Mall", includeRemoved: false, limit: 10);

        Assert.Equal(DemoSanctions.OlgaEmbargo, typo.Hits[0].Entry.Id);
        Assert.Equal(DemoSanctions.MalloryWatchlist, prefix.Hits[0].Entry.Id);
        Assert.Equal("Mallory Watchlist", prefix.Hits[0].Entry.FullName);
    }

    [Fact]
    public async Task A_missing_index_is_unavailable_not_an_empty_list()
    {
        // Nothing indexed yet: screening must wait, never clear.
        await Assert.ThrowsAsync<Application.UseCases.Sanctions.Repositories.SearchUnavailableException>(
            () => Matcher.FindCandidatesAsync(ScreenedName.Parse("Rahim Uddin")));
    }

    [Fact]
    public async Task Checks_are_found_by_name_and_outcome_but_never_return_the_name()
    {
        var flagged = Guid.CreateVersion7();
        var cleared = Guid.CreateVersion7();
        await Indexer.ApplyAsync(ChecksTopic, CheckChange(flagged, "Flagged", "ivan sanctioned", "2026-12-17T09:00:00Z"), CancellationToken.None);
        await Indexer.ApplyAsync(ChecksTopic, CheckChange(cleared, "Cleared", "rahim uddin", "2026-12-17T10:00:00Z"), CancellationToken.None);
        await Client.Indices.RefreshAsync(_options.ChecksAlias);
        var search = new ElasticsearchScreeningCheckSearch(Client, Options.Create(_options));

        var byName = await search.SearchAsync("Ivan Sanctionned", null, null, null, 1, 20);
        var byOutcome = await search.SearchAsync(null, "Cleared", null, null, 1, 20);
        var byTime = await search.SearchAsync(null, null, new DateTime(2026, 12, 17, 9, 30, 0, DateTimeKind.Utc), null, 1, 20);
        var byReason = await search.SearchAsync("sanctions-match", null, null, null, 1, 20);

        Assert.Equal([flagged], byName.Items.Select(item => item.Id));
        Assert.Equal([cleared], byOutcome.Items.Select(item => item.Id));
        Assert.Equal([cleared], byTime.Items.Select(item => item.Id));
        Assert.Equal([flagged], byReason.Items.Select(item => item.Id));

        var raw = await Client.GetAsync<ScreeningCheckDocument>(_options.ChecksAlias, flagged.ToString());
        Assert.Null(raw.Source!.ScreenedName); // excluded from _source: indexed, never returned
    }

    private CdcChange CheckChange(Guid id, string status, string name, string screenedOn) =>
        CdcChange.Parse(Utf8($$"""{"id":"{{id}}"}"""), Utf8($$"""
            {"id":"{{id}}","kind":"Customer","status":"{{status}}","reason_code":{{(status == "Flagged" ? "\"sanctions-match\"" : "null")}},
             "customer_id":"{{Guid.NewGuid()}}","screened_name":"{{name}}","name_erased_on_utc":null,"transfer_id":null,
             "sender_customer_id":null,"recipient_customer_id":null,"amount":null,"currency":null,
             "source_event_id":"{{Guid.NewGuid()}}","requested_on_utc":"{{screenedOn}}","screened_on_utc":"{{screenedOn}}",
             "matched_sanctions_entry_id":null,"match_score":null,"__op":"c","__lsn":{{++_lsn}}}
            """), valueIsNull: false);
}
