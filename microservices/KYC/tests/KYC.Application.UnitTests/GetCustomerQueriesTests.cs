using KYC.Application.Abstractions.Identity;
using KYC.Application.UnitTests.Support;
using KYC.Application.UseCases.Customers.DTOs;
using KYC.Application.UseCases.Customers.Queries;
using KYC.Application.UseCases.Customers.Repositories;
using Mehedi.Application.SharedKernel.Enums;
using Mehedi.Core.SharedKernel;
using NSubstitute;

namespace KYC.Application.UnitTests;

public class GetCustomerByIdQueryHandlerTests
{
    private readonly ICustomerQueryRepository _repository = Substitute.For<ICustomerQueryRepository>();
    private readonly PassThroughCacheService _cache = new();
    private readonly GetCustomerByIdQueryHandler _handler;

    public GetCustomerByIdQueryHandlerTests() => _handler = new GetCustomerByIdQueryHandler(_repository, _cache, SystemCaller.Instance);

    [Fact]
    public async Task An_existing_customer_is_returned()
    {
        var id = Guid.NewGuid();
        var model = new CustomerQueryModel(id, "Ada", "Lovelace", new DateTime(1990, 5, 17));
        _repository.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(model);

        var result = await _handler.Handle(new GetCustomerByIdQuery(id), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Same(model, result.Value);
        Assert.Equal("Ada Lovelace", result.Value.FullName);
    }

    [Fact]
    public async Task An_unknown_customer_is_reported_as_not_found()
    {
        var id = Guid.NewGuid();
        _repository.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(Task.FromResult<CustomerQueryModel>(null!));

        var result = await _handler.Handle(new GetCustomerByIdQuery(id), CancellationToken.None);

        Assert.Equal(ResultStatus.NotFound, result.Status);
        Assert.Contains(result.Errors, error => error.Contains(id.ToString()));
    }

    [Fact]
    public async Task The_customer_is_cached_under_the_generation_shared_with_the_projection()
    {
        var id = Guid.NewGuid();
        _repository.GetByIdAsync(id, Arg.Any<CancellationToken>()).Returns(new CustomerQueryModel(id, "Ada", "Lovelace", new DateTime(1990, 5, 17)));

        await _handler.Handle(new GetCustomerByIdQuery(id), CancellationToken.None);

        // First the generation (the key the projection removes), then the customer within that generation.
        Assert.Equal(2, _cache.RequestedKeys.Count);
        Assert.Equal(GetCustomerByIdQueryHandler.CacheKeyFor(id), _cache.RequestedKeys[0]);
        Assert.StartsWith($"GetCustomerByIdQuery_{id}_", _cache.RequestedKeys[1]);
        Assert.NotEqual(_cache.RequestedKeys[0], _cache.RequestedKeys[1]);
    }

    [Fact]
    public void Different_customers_use_different_cache_keys()
    {
        Assert.NotEqual(
            GetCustomerByIdQueryHandler.CacheKeyFor(Guid.NewGuid()),
            GetCustomerByIdQueryHandler.CacheKeyFor(Guid.NewGuid()));
    }
}

public class GetAllCustomerQueryHandlerTests
{
    private readonly ICustomerQueryRepository _repository = Substitute.For<ICustomerQueryRepository>();
    private readonly PassThroughCacheService _cache = new();
    private readonly GetAllCustomerQueryHandler _handler;

    public GetAllCustomerQueryHandlerTests() => _handler = new GetAllCustomerQueryHandler(_repository, _cache);

    [Fact]
    public async Task The_requested_page_is_returned_with_the_total()
    {
        var customers = new[]
        {
            new CustomerQueryModel(Guid.NewGuid(), "Ada", "Lovelace", new DateTime(1990, 5, 17)),
            new CustomerQueryModel(Guid.NewGuid(), "Grace", "Hopper", new DateTime(1985, 12, 9))
        };
        _repository.GetCollectionAsync(3, 2, Arg.Any<CancellationToken>())
            .Returns(new PagedResult<CustomerQueryModel>(42, customers));

        var result = await _handler.Handle(new GetAllCustomerQuery(3, 2), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal(42, result.Value.Total);
        Assert.Equal(3, result.Value.Page);
        Assert.Equal(2, result.Value.PageSize);
        Assert.Equal(customers, result.Value.Items);
    }

    [Fact]
    public async Task The_defaults_are_page_1_of_20()
    {
        _repository.GetCollectionAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(PagedResult.Empty<CustomerQueryModel>());

        var result = await _handler.Handle(new GetAllCustomerQuery(), CancellationToken.None);

        await _repository.Received(1).GetCollectionAsync(1, 20, Arg.Any<CancellationToken>());
        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Empty(result.Value.Items);
        Assert.Equal(0, result.Value.Total);
    }

    [Fact]
    public async Task Pages_are_cached_under_the_list_generation_shared_with_the_projection()
    {
        _repository.GetCollectionAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(PagedResult.Empty<CustomerQueryModel>());

        await _handler.Handle(new GetAllCustomerQuery(2, 50), CancellationToken.None);

        // First the generation (the key the projection removes), then the page within that generation.
        Assert.Equal(2, _cache.RequestedKeys.Count);
        Assert.Equal(GetAllCustomerQueryHandler.CacheKey, _cache.RequestedKeys[0]);
        Assert.StartsWith(GetAllCustomerQueryHandler.CacheKey + "_", _cache.RequestedKeys[1]);
        Assert.EndsWith("_2_50", _cache.RequestedKeys[1]);
    }
}

public class GetAllCustomerQueryValidatorTests
{
    private readonly GetAllCustomerQueryValidator _validator = new();

    [Fact]
    public void The_defaults_are_valid() =>
        Assert.True(_validator.Validate(new GetAllCustomerQuery()).IsValid);

    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, 100)]
    [InlineData(100_000, 100)]
    public void Pages_and_page_sizes_in_range_are_valid(int page, int pageSize) =>
        Assert.True(_validator.Validate(new GetAllCustomerQuery(page, pageSize)).IsValid);

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(100_001)]
    public void A_page_outside_1_to_100000_is_invalid(int page) =>
        Assert.Contains(_validator.Validate(new GetAllCustomerQuery(page)).Errors,
            error => error.PropertyName == nameof(GetAllCustomerQuery.Page));

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(101)]
    public void A_page_size_outside_1_to_100_is_invalid(int pageSize) =>
        Assert.Contains(_validator.Validate(new GetAllCustomerQuery(PageSize: pageSize)).Errors,
            error => error.PropertyName == nameof(GetAllCustomerQuery.PageSize));
}
