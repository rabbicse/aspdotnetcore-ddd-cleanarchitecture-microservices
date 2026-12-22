using Elastic.Clients.Elasticsearch;
using KYC.Application.UseCases.Customers.IntegrationEvents;
using KYC.Application.UseCases.Customers.Projections;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.Aggregates.CustomerAggregate.Events;
using KYC.Domain.SeedWork;
using KYC.Domain.ValueObjects;
using KYC.Infrastructure.IntegrationTests.Fixtures;
using KYC.Search.Elasticsearch.Infrastructure;
using KYC.Search.Elasticsearch.Infrastructure.Projections;
using KYC.Search.Elasticsearch.Infrastructure.Index;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace KYC.Infrastructure.IntegrationTests;

/// <summary>
/// The search index on a real Elasticsearch 8.15: index creation behind the alias, the projection's upserts and
/// deletes, status updates, and fuzzy / prefix / filtered search.
/// </summary>
[Trait("Category", "Integration")]
public sealed class ElasticsearchSearchTests(ElasticsearchFixture fixture) : IClassFixture<ElasticsearchFixture>, IDisposable
{
    private static readonly TimeProvider Clock = TimeProvider.System;

    // A fresh alias per test keeps the tests independent while sharing one container.
    private readonly SearchOptions _options = new() { IndexAlias = $"kyc-customers-{Guid.NewGuid():N}" };
    private ElasticsearchClient? _client;
    private ElasticsearchCustomerSearch? _search;

    private ElasticsearchClient Client => _client ??= fixture.CreateClient(_options.IndexAlias);

    private ElasticsearchCustomerSearch Search => _search ??= new ElasticsearchCustomerSearch(
        Client, Options.Create(_options), NullLogger<ElasticsearchCustomerSearch>.Instance);

    private SearchCustomerProjection Projection => new(Search);

    public void Dispose() => _search?.Dispose();

    private static Customer NewCustomer(string firstName, string lastName, string city = "London") =>
        Customer.Register(
            PersonName.Create(firstName, lastName),
            DateOfBirth.Create(new DateOnly(1990, 5, 17), Clock),
            new Address("1 Main Street", city, "State", "United Kingdom", "AB1 2CD"),
            Clock);

    /// <summary>What KYC.Worker hands the projection for the customer's last <typeparamref name="TEvent"/>.</summary>
    private static CustomerProjectionContext Last<TEvent>(Customer customer) where TEvent : IDomainEvent => new(
        (CustomerIntegrationEvent)new CustomerIntegrationEventMapper().Map(customer.DomainEvents.OfType<TEvent>().Last())!.Event,
        CustomerSnapshot.From(customer));

    private async Task<Customer> IndexAsync(string firstName, string lastName)
    {
        var customer = NewCustomer(firstName, lastName);
        await Projection.ProjectAsync(Last<CustomerCreatedDomainEvent>(customer), CancellationToken.None);
        return customer;
    }

    /// <summary>Makes the writes so far visible to search (Elasticsearch refreshes about once a second on its own).</summary>
    private async Task RefreshAsync() => await Client.Indices.RefreshAsync(_options.IndexAlias);

    [Fact]
    public async Task The_index_is_created_once_behind_the_alias_with_the_strict_mapping()
    {
        await Search.EnsureIndexAsync(CancellationToken.None);
        await Search.EnsureIndexAsync(CancellationToken.None);

        // A second instance (another API replica) finds it already there.
        using var other = new ElasticsearchCustomerSearch(Client, Options.Create(_options), NullLogger<ElasticsearchCustomerSearch>.Instance);
        await other.EnsureIndexAsync(CancellationToken.None);

        var alias = await Client.Indices.GetAliasAsync(new Elastic.Clients.Elasticsearch.IndexManagement.GetAliasRequest((Names)_options.IndexAlias));
        Assert.True(alias.IsValidResponse, alias.DebugInformation);
        Assert.Equal([_options.IndexName], alias.Values.Keys);

        var mapping = await Client.Indices.GetMappingAsync(new Elastic.Clients.Elasticsearch.IndexManagement.GetMappingRequest(_options.IndexName));
        var properties = mapping.Mappings[_options.IndexName].Mappings.Properties!;
        var names = properties.Select(property => property.Key.Name).ToList();
        Assert.Contains("fullName", names);
        Assert.Equal(Elastic.Clients.Elasticsearch.Mapping.DynamicMapping.Strict, mapping.Mappings[_options.IndexName].Mappings.Dynamic);
        Assert.DoesNotContain("dob", names);
        Assert.DoesNotContain("street", names);
        Assert.DoesNotContain("zipCode", names);
    }

    [Fact]
    public async Task An_existing_index_is_given_the_configured_number_of_replicas_at_startup()
    {
        // Created on a single node with the default: no replica, so the cluster stays green.
        await Search.EnsureIndexAsync(CancellationToken.None);
        Assert.Equal("0", await ReplicasAsync());

        // The same index after a move to a cluster (Search:NumberOfReplicas=1, the ha overlay).
        var clustered = new SearchOptions { IndexAlias = _options.IndexAlias, NumberOfReplicas = 1 };
        using var restarted = new ElasticsearchCustomerSearch(Client, Options.Create(clustered), NullLogger<ElasticsearchCustomerSearch>.Instance);
        await restarted.EnsureIndexAsync(CancellationToken.None);

        Assert.Equal("1", await ReplicasAsync());
    }

    private async Task<string?> ReplicasAsync()
    {
        var response = await Client.Indices.GetSettingsAsync(
            new Elastic.Clients.Elasticsearch.IndexManagement.GetIndicesSettingsRequest((Indices)_options.IndexName));
        Assert.True(response.IsValidResponse, response.DebugInformation);
        // Elasticsearch answers {"index": {"number_of_replicas": "1", ...}}: the client reads it into Settings.Index.
        var settings = response.Settings[_options.IndexName].Settings;
        var replicas = settings?.NumberOfReplicas ?? settings?.Index?.NumberOfReplicas;
        return replicas?.Match(number => number.ToString(System.Globalization.CultureInfo.InvariantCulture), text => text);
    }

    [Fact]
    public async Task A_projected_customer_is_found_by_name_and_replaying_does_not_duplicate_it()
    {
        var customer = NewCustomer("Ada", "Lovelace");
        var created = Last<CustomerCreatedDomainEvent>(customer);
        await Projection.ProjectAsync(created, CancellationToken.None);
        await Projection.ProjectAsync(created, CancellationToken.None);
        await RefreshAsync();

        var results = await Search.SearchAsync("lovelace", null, 1, 10, CancellationToken.None);

        var hit = Assert.Single(results.Hits);
        Assert.Equal(1, results.Total);
        Assert.Equal(customer.Id, hit.Id);
        Assert.Equal("Ada Lovelace", hit.FullName);
        Assert.Equal("Pending", hit.Status);
        Assert.NotNull(hit.Score);
        Assert.Contains(hit.Highlights, fragment => fragment.Contains("<em>", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_stored_document_has_no_date_of_birth_or_street()
    {
        var customer = await IndexAsync("Ada", "Lovelace");

        var document = await Client.GetAsync<Dictionary<string, object>>(_options.IndexAlias, customer.Id.ToString());

        Assert.True(document.Found);
        Assert.Equal(
            ["city", "country", "firstName", "fullName", "id", "lastName", "status", "updatedOn"],
            document.Source!.Keys.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("Lovelase")]  // one typo
    [InlineData("lovleace")]  // transposition
    [InlineData("Ada Lovelase")]
    public async Task Search_tolerates_typos(string query)
    {
        var customer = await IndexAsync("Ada", "Lovelace");
        await IndexAsync("Grace", "Hopper");
        await RefreshAsync();

        var results = await Search.SearchAsync(query, null, 1, 10, CancellationToken.None);

        Assert.Equal(customer.Id, Assert.Single(results.Hits).Id);
    }

    [Fact]
    public async Task Search_matches_name_prefixes()
    {
        var customer = await IndexAsync("Ada", "Lovelace");
        await IndexAsync("Grace", "Hopper");
        await RefreshAsync();

        var results = await Search.SearchAsync("lov", null, 1, 10, CancellationToken.None);

        Assert.Equal(customer.Id, Assert.Single(results.Hits).Id);
    }

    [Fact]
    public async Task Status_changes_are_projected_and_the_status_filter_applies()
    {
        var verified = await IndexAsync("Ada", "Smith");
        var rejected = await IndexAsync("Bob", "Smith");
        var pending = await IndexAsync("Cy", "Smith");

        verified.Verify(Clock);
        await Projection.ProjectAsync(Last<CustomerVerifiedDomainEvent>(verified), CancellationToken.None);
        rejected.Reject("Document expired", Clock);
        await Projection.ProjectAsync(Last<CustomerRejectedDomainEvent>(rejected), CancellationToken.None);
        await RefreshAsync();

        var all = await Search.SearchAsync("smith", null, 1, 10, CancellationToken.None);
        var onlyVerified = await Search.SearchAsync("smith", "Verified", 1, 10, CancellationToken.None);
        var onlyRejected = await Search.SearchAsync("smith", "Rejected", 1, 10, CancellationToken.None);
        var onlyPending = await Search.SearchAsync("smith", "Pending", 1, 10, CancellationToken.None);

        Assert.Equal(3, all.Total);
        Assert.Equal(verified.Id, Assert.Single(onlyVerified.Hits).Id);
        Assert.Equal(rejected.Id, Assert.Single(onlyRejected.Hits).Id);
        Assert.Equal(pending.Id, Assert.Single(onlyPending.Hits).Id);
    }

    [Fact]
    public async Task An_update_replaces_the_names_that_match()
    {
        var customer = await IndexAsync("Ada", "Lovelace");
        customer.UpdateDetails(PersonName.Create("Augusta", "King"), DateOfBirth.Create(new DateOnly(1990, 5, 17), Clock), null, Clock);
        await Projection.ProjectAsync(Last<CustomerUpdatedDomainEvent>(customer), CancellationToken.None);
        await RefreshAsync();

        Assert.Empty((await Search.SearchAsync("lovelace", null, 1, 10, CancellationToken.None)).Hits);
        Assert.Equal(customer.Id, Assert.Single((await Search.SearchAsync("king", null, 1, 10, CancellationToken.None)).Hits).Id);
    }

    [Fact]
    public async Task A_deleted_customer_is_no_longer_found_and_deleting_again_is_harmless()
    {
        var customer = await IndexAsync("Ada", "Lovelace");
        customer.Delete(Clock);
        var deleted = Last<CustomerDeletedDomainEvent>(customer);

        await Projection.ProjectAsync(deleted, CancellationToken.None);
        await Search.DeleteAsync(customer.Id, CancellationToken.None);
        await RefreshAsync();

        Assert.Empty((await Search.SearchAsync("lovelace", null, 1, 10, CancellationToken.None)).Hits);
    }

    [Fact]
    public async Task A_status_update_for_an_unindexed_customer_reports_it_missing()
    {
        await Search.EnsureIndexAsync(CancellationToken.None);

        Assert.False(await Search.UpdateStatusAsync(Guid.NewGuid(), "Verified", DateTime.UtcNow, CancellationToken.None));
    }

    [Fact]
    public async Task Results_are_paged_with_the_total_across_pages()
    {
        for (var i = 0; i < 5; i++)
        {
            await IndexAsync($"Person{i}", "Pager");
        }

        await RefreshAsync();

        var page1 = await Search.SearchAsync("pager", null, 1, 2, CancellationToken.None);
        var page3 = await Search.SearchAsync("pager", null, 3, 2, CancellationToken.None);

        Assert.Equal(5, page1.Total);
        Assert.Equal(2, page1.Hits.Count);
        Assert.Single(page3.Hits);
        Assert.Empty(page1.Hits.Select(hit => hit.Id).Intersect(page3.Hits.Select(hit => hit.Id)));
    }

    [Fact]
    public async Task Searching_before_anything_was_indexed_returns_no_hits()
    {
        var results = await Search.SearchAsync("anyone", null, 1, 10, CancellationToken.None);

        Assert.Equal(0, results.Total);
        Assert.Empty(results.Hits);
    }
}
