using KYC.Application.UseCases.Customers.DTOs;
using KYC.Application.UseCases.Customers.Queries;
using KYC.Application.UseCases.Customers.Repositories;
using Mehedi.Application.SharedKernel.Enums;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace KYC.Application.UnitTests;

public class SearchCustomersQueryValidatorTests
{
    private readonly SearchCustomersQueryValidator _validator = new();

    [Theory]
    [InlineData("a")]
    [InlineData("Ada Lovelace")]
    public void A_query_of_1_to_100_characters_is_valid(string text) =>
        Assert.True(_validator.Validate(new SearchCustomersQuery(text)).IsValid);

    [Fact]
    public void A_query_of_exactly_100_characters_is_valid() =>
        Assert.True(_validator.Validate(new SearchCustomersQuery(new string('a', 100))).IsValid);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_query_is_invalid(string text) =>
        AssertInvalid(new SearchCustomersQuery(text), nameof(SearchCustomersQuery.Query));

    [Fact]
    public void A_query_longer_than_100_characters_is_invalid() =>
        AssertInvalid(new SearchCustomersQuery(new string('a', 101)), nameof(SearchCustomersQuery.Query));

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_page_below_1_is_invalid(int page) =>
        AssertInvalid(new SearchCustomersQuery("ada", Page: page), nameof(SearchCustomersQuery.Page));

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void A_page_size_outside_1_to_100_is_invalid(int pageSize) =>
        AssertInvalid(new SearchCustomersQuery("ada", PageSize: pageSize), nameof(SearchCustomersQuery.PageSize));

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public void A_page_size_of_1_to_100_is_valid(int pageSize) =>
        Assert.True(_validator.Validate(new SearchCustomersQuery("ada", PageSize: pageSize)).IsValid);

    [Fact]
    public void Paging_past_the_result_window_is_invalid() =>
        AssertInvalid(new SearchCustomersQuery("ada", Page: 101, PageSize: 100), nameof(SearchCustomersQuery.Page));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Pending")]
    [InlineData("verified")]
    [InlineData("REJECTED")]
    public void The_status_is_optional_and_case_insensitive(string? status) =>
        Assert.True(_validator.Validate(new SearchCustomersQuery("ada", status)).IsValid);

    [Theory]
    [InlineData("Approved")]
    [InlineData("1")]
    public void An_unknown_status_is_invalid(string status) =>
        AssertInvalid(new SearchCustomersQuery("ada", status), nameof(SearchCustomersQuery.Status));

    private void AssertInvalid(SearchCustomersQuery query, string property)
    {
        var result = _validator.Validate(query);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.PropertyName == property);
    }
}

public class SearchCustomersQueryHandlerTests
{
    private readonly ICustomerSearch _search = Substitute.For<ICustomerSearch>();
    private readonly SearchCustomersQueryHandler _handler;

    public SearchCustomersQueryHandlerTests() => _handler = new SearchCustomersQueryHandler(_search);

    [Fact]
    public async Task The_hits_are_returned_as_they_come_from_the_index()
    {
        var expected = new CustomerSearchResults(1, 2, 10, [new CustomerSearchHit(Guid.NewGuid(), "Ada Lovelace", "Pending", 1.5, [])]);
        _search.SearchAsync("ada", null, 2, 10, Arg.Any<CancellationToken>()).Returns(expected);

        var result = await _handler.Handle(new SearchCustomersQuery("ada", null, 2, 10), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Same(expected, result.Value);
    }

    [Fact]
    public async Task The_query_is_trimmed_and_the_status_normalised_to_the_indexed_value()
    {
        _search.SearchAsync(default!, default, default, default, default).ReturnsForAnyArgs(CustomerSearchResults.Empty(1, 20));

        await _handler.Handle(new SearchCustomersQuery("  ada  ", "vErIfIeD"), CancellationToken.None);

        await _search.Received(1).SearchAsync("ada", "Verified", 1, 20, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task An_unavailable_search_engine_is_reported_as_unavailable_not_thrown()
    {
        _search.SearchAsync(default!, default, default, default, default)
            .ThrowsAsyncForAnyArgs(new CustomerSearchUnavailableException("down"));

        var result = await _handler.Handle(new SearchCustomersQuery("ada"), CancellationToken.None);

        Assert.Equal(ResultStatus.Unavailable, result.Status);
    }
}
