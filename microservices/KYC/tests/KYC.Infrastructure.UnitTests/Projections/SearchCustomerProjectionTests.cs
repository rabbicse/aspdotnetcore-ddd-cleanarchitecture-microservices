using KYC.Domain.ValueObjects;
using KYC.Infrastructure.UnitTests.Analytics;
using KYC.Search.Elasticsearch.Infrastructure.Index;
using KYC.Search.Elasticsearch.Infrastructure.Projections;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace KYC.Infrastructure.UnitTests.Projections;

public class SearchCustomerProjectionTests
{
    private readonly SettableClock _clock = new(AnalyticsTestData.RegisteredAt);
    private readonly ICustomerSearchIndex _index = Substitute.For<ICustomerSearchIndex>();
    private readonly SearchCustomerProjection _projection;

    public SearchCustomerProjectionTests() => _projection = new SearchCustomerProjection(_index);

    private Task ProjectLastAsync(KYC.Domain.Aggregates.CustomerAggregate.Customer customer) =>
        _projection.ProjectAsync(AnalyticsTestData.Context(customer, customer.DomainEvents.Last()), CancellationToken.None);

    [Fact]
    public async Task A_registered_customer_is_indexed_with_only_its_searchable_fields()
    {
        var customer = AnalyticsTestData.Register(_clock);

        await ProjectLastAsync(customer);

        await _index.Received(1).UpsertAsync(
            Arg.Is<CustomerSearchDocument>(document =>
                document.Id == customer.Id.ToString() &&
                document.FullName == "Ada Lovelace" &&
                document.Status == "Pending" &&
                document.City == "London" &&
                document.Country == "United Kingdom" &&
                document.UpdatedOn == AnalyticsTestData.RegisteredAt.UtcDateTime),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public void The_document_has_no_date_of_birth_street_state_zip_code_or_rejection_reason()
    {
        var names = typeof(CustomerSearchDocument).GetProperties().Select(property => property.Name).ToList();

        foreach (var personal in new[] { "Dob", "DateOfBirth", "Street", "State", "ZipCode", "RejectionReason", "Reason" })
        {
            Assert.DoesNotContain(personal, names);
        }
    }

    [Fact]
    public async Task An_empty_address_is_indexed_without_city_or_country()
    {
        var customer = KYC.Domain.Aggregates.CustomerAggregate.Customer.Register(
            PersonName.Create("Ada", "Lovelace"), DateOfBirth.Create(new DateOnly(1990, 5, 17), _clock), Address.Empty, _clock);

        await ProjectLastAsync(customer);

        await _index.Received(1).UpsertAsync(
            Arg.Is<CustomerSearchDocument>(document => document.City == null && document.Country == null),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_status_change_reindexes_the_current_state()
    {
        var customer = AnalyticsTestData.Register(_clock);
        customer.Verify(_clock);

        await ProjectLastAsync(customer);

        await _index.Received(1).UpsertAsync(
            Arg.Is<CustomerSearchDocument>(document => document.Status == "Verified"), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_deleted_customer_is_removed_from_the_index()
    {
        var customer = AnalyticsTestData.Register(_clock);
        customer.Delete(_clock);

        await ProjectLastAsync(customer);

        await _index.Received(1).DeleteAsync(customer.Id, Arg.Any<CancellationToken>());
        await _index.DidNotReceiveWithAnyArgs().UpsertAsync(default!, default);
    }

    [Fact]
    public async Task An_index_failure_propagates_so_the_message_is_retried()
    {
        var customer = AnalyticsTestData.Register(_clock);
        _index.UpsertAsync(Arg.Any<CustomerSearchDocument>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("elasticsearch down"));

        await Assert.ThrowsAsync<HttpRequestException>(() => ProjectLastAsync(customer));
    }

    [Fact]
    public async Task Replaying_an_event_writes_the_same_document_again()
    {
        var customer = AnalyticsTestData.Register(_clock);

        await ProjectLastAsync(customer);
        await ProjectLastAsync(customer);

        var documents = _index.ReceivedCalls().Select(call => call.GetArguments()[0]).OfType<CustomerSearchDocument>().ToList();
        Assert.Equal(2, documents.Count);
        Assert.Equal(documents[0], documents[1]);
    }
}
