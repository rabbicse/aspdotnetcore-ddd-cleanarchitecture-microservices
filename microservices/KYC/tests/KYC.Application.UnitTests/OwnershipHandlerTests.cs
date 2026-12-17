using KYC.Application.Abstractions.Idempotency;
using KYC.Application.Abstractions.Identity;
using KYC.Application.Abstractions.Jobs;
using KYC.Application.UnitTests.Support;
using KYC.Application.UseCases.Customers.Commands;
using KYC.Application.UseCases.Customers.DTOs;
using KYC.Application.UseCases.Customers.Jobs;
using KYC.Application.UseCases.Customers.Queries;
using KYC.Application.UseCases.Customers.Repositories;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.SeedWork;
using KYC.Domain.ValueObjects;
using Mehedi.Application.SharedKernel.Enums;
using Mehedi.Application.SharedKernel.Responses;
using Mehedi.Mediator;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace KYC.Application.UnitTests;

/// <summary>A customer acts only on their own record; operators and the service itself on any.</summary>
public class OwnershipHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
    private readonly TimeProvider _clock = new FixedTimeProvider(Now);
    private readonly ICustomerRepository _repository = Substitute.For<ICustomerRepository>();
    private readonly ICustomerQueryRepository _queries = Substitute.For<ICustomerQueryRepository>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();

    public OwnershipHandlerTests() => _unitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>()).Returns(true);

    private Customer Owned(string? ownerId)
    {
        var customer = Customer.Register(
            PersonName.Create("Ada", "Lovelace"), DateOfBirth.Create(new DateOnly(1990, 5, 17), _clock), null, _clock, ownerId);
        customer.ClearDomainEvents();
        _repository.GetByIdAsync(customer.Id, Arg.Any<CancellationToken>()).Returns(customer);
        return customer;
    }

    private static CreateCustomerCommand NewCustomer() => new() { FirstName = "Ada", LastName = "Lovelace", Dob = new DateTime(1990, 5, 17) };

    private CreateCustomerCommandHandler CreateHandler(ICurrentCaller caller) =>
        new(_repository, _unitOfWork, new InMemoryIdempotencyStore(), NullLogger<CreateCustomerCommandHandler>.Instance, _clock, caller);

    [Fact]
    public void Can_access_follows_the_ownership_rule()
    {
        Assert.True(TestCaller.Customer("u1").CanAccess("u1"));
        Assert.False(TestCaller.Customer("u1").CanAccess("u2"));
        Assert.False(TestCaller.Customer("u1").CanAccess(null));
        Assert.True(TestCaller.Operator().CanAccess("u2"));
        Assert.True(TestCaller.Operator().CanAccess(null));
        Assert.True(SystemCaller.Instance.CanAccess("u2"));
        Assert.Null(SystemCaller.Instance.UserId);
    }

    [Fact]
    public async Task A_new_customer_belongs_to_the_caller()
    {
        Customer? added = null;
        await _repository.AddAsync(Arg.Do<Customer>(c => added = c), Arg.Any<CancellationToken>());

        var result = await CreateHandler(TestCaller.Customer("u1")).Handle(NewCustomer(), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal("u1", added?.OwnerId);
    }

    [Fact]
    public async Task An_owner_set_on_the_command_wins_over_the_caller()
    {
        Customer? added = null;
        await _repository.AddAsync(Arg.Do<Customer>(c => added = c), Arg.Any<CancellationToken>());
        var command = NewCustomer();
        command.OwnerId = "queued-by";

        await CreateHandler(SystemCaller.Instance).Handle(command, CancellationToken.None);

        Assert.Equal("queued-by", added?.OwnerId);
    }

    [Fact]
    public async Task Without_a_user_the_customer_has_no_owner_and_no_limit_applies()
    {
        Customer? added = null;
        await _repository.AddAsync(Arg.Do<Customer>(c => added = c), Arg.Any<CancellationToken>());

        var result = await CreateHandler(SystemCaller.Instance).Handle(NewCustomer(), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Null(added?.OwnerId);
        await _repository.DidNotReceiveWithAnyArgs().ExistsForOwnerAsync(default!, default);
    }

    [Fact]
    public async Task A_user_who_already_has_a_customer_cannot_register_another()
    {
        _repository.ExistsForOwnerAsync("u1", Arg.Any<CancellationToken>()).Returns(true);

        var result = await CreateHandler(TestCaller.Customer("u1")).Handle(NewCustomer(), CancellationToken.None);

        Assert.Equal(ResultStatus.Conflict, result.Status);
        await _repository.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
        await _unitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task Only_the_owner_or_an_operator_may_update()
    {
        var customer = Owned("u1");
        UpdateCustomerCommand Update() => new() { Id = customer.Id, FirstName = "Ada", LastName = "Byron", Dob = new DateTime(1990, 5, 17) };

        var byOther = await new UpdateCustomerCommandHandler(_repository, _unitOfWork, _clock, TestCaller.Customer("u2"))
            .Handle(Update(), CancellationToken.None);
        Assert.Equal(ResultStatus.Forbidden, byOther.Status);
        Assert.Equal("Lovelace", customer.Name.LastName);

        var byOwner = await new UpdateCustomerCommandHandler(_repository, _unitOfWork, _clock, TestCaller.Customer("u1"))
            .Handle(Update(), CancellationToken.None);
        Assert.Equal(ResultStatus.Ok, byOwner.Status);

        var byOperator = await new UpdateCustomerCommandHandler(_repository, _unitOfWork, _clock, TestCaller.Operator())
            .Handle(Update(), CancellationToken.None);
        Assert.Equal(ResultStatus.Ok, byOperator.Status);
    }

    [Fact]
    public async Task An_unowned_customer_can_be_updated_only_by_an_operator()
    {
        var customer = Owned(ownerId: null);
        var command = new UpdateCustomerCommand { Id = customer.Id, FirstName = "Ada", LastName = "Byron", Dob = new DateTime(1990, 5, 17) };

        var result = await new UpdateCustomerCommandHandler(_repository, _unitOfWork, _clock, TestCaller.Customer("u1"))
            .Handle(command, CancellationToken.None);

        Assert.Equal(ResultStatus.Forbidden, result.Status);
    }

    [Fact]
    public async Task Reading_someone_elses_customer_is_forbidden()
    {
        var id = Guid.NewGuid();
        _queries.GetByIdAsync(id, Arg.Any<CancellationToken>())
            .Returns(new CustomerQueryModel(id, "Ada", "Lovelace", new DateTime(1990, 5, 17)) { OwnerId = "u1" });
        var cache = new PassThroughCacheService();

        var byOther = await new GetCustomerByIdQueryHandler(_queries, cache, TestCaller.Customer("u2"))
            .Handle(new GetCustomerByIdQuery(id), CancellationToken.None);
        var byOwner = await new GetCustomerByIdQueryHandler(_queries, cache, TestCaller.Customer("u1"))
            .Handle(new GetCustomerByIdQuery(id), CancellationToken.None);

        Assert.Equal(ResultStatus.Forbidden, byOther.Status);
        Assert.Equal(ResultStatus.Ok, byOwner.Status);
    }

    [Fact]
    public async Task Me_finds_the_callers_customer_by_owner()
    {
        var model = new CustomerQueryModel(Guid.NewGuid(), "Ada", "Lovelace", new DateTime(1990, 5, 17)) { OwnerId = "u1" };
        _queries.GetByOwnerAsync("u1", Arg.Any<CancellationToken>()).Returns(model);

        var mine = await new GetMyCustomerQueryHandler(_queries, TestCaller.Customer("u1")).Handle(new GetMyCustomerQuery(), CancellationToken.None);
        var none = await new GetMyCustomerQueryHandler(_queries, TestCaller.Customer("u2")).Handle(new GetMyCustomerQuery(), CancellationToken.None);
        var noUser = await new GetMyCustomerQueryHandler(_queries, SystemCaller.Instance).Handle(new GetMyCustomerQuery(), CancellationToken.None);

        Assert.Same(model, mine.Value);
        Assert.Equal(ResultStatus.NotFound, none.Status);
        Assert.Equal(ResultStatus.NotFound, noUser.Status);
    }

    [Fact]
    public async Task A_queued_registration_creates_the_customer_for_the_user_who_queued_it()
    {
        var sender = Substitute.For<ISender>();
        CreateCustomerCommand? sent = null;
        sender.Send(Arg.Do<CreateCustomerCommand>(c => sent = c), Arg.Any<CancellationToken>())
            .Returns(Result<IdempotentResponse<CreatedCustomerResponse>>.Success(IdempotentResponse.Created(new CreatedCustomerResponse(Guid.NewGuid()))));

        await new CreateCustomerJobHandler(sender).HandleAsync(
            new CreateCustomerJob(NewCustomer(), "u1"), new JobContext(new JobId(Guid.CreateVersion7()), 1, 5), CancellationToken.None);

        Assert.Equal("u1", sent?.OwnerId);
    }
}
