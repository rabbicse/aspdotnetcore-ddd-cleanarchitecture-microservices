using KYC.Application.Abstractions.Identity;
using KYC.Application.UnitTests.Support;
using KYC.Application.UseCases.Customers.Commands;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.Aggregates.CustomerAggregate.Events;
using KYC.Domain.Enums;
using KYC.Domain.SeedWork;
using KYC.Domain.ValueObjects;
using Mehedi.Application.SharedKernel.Enums;
using NSubstitute;

namespace KYC.Application.UnitTests;

/// <summary>The use cases that change an existing customer: update, verify, reject and delete.</summary>
public class CustomerLifecycleHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 28, 12, 0, 0, TimeSpan.Zero);
    private readonly TimeProvider _clock = new FixedTimeProvider(Now);
    private readonly ICustomerRepository _repository = Substitute.For<ICustomerRepository>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly Customer _customer;

    public CustomerLifecycleHandlerTests()
    {
        _customer = Customer.Register(
            PersonName.Create("Ada", "Lovelace"), DateOfBirth.Create(new DateOnly(1990, 5, 17), _clock), null, _clock);
        _customer.ClearDomainEvents();

        _repository.GetByIdAsync(_customer.Id, Arg.Any<CancellationToken>()).Returns(_customer);
        _unitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>()).Returns(true);
    }

    private static UpdateCustomerCommand ValidUpdate(Guid id) => new()
    {
        Id = id,
        FirstName = "Grace",
        LastName = "Hopper",
        Dob = new DateTime(1985, 12, 9)
    };

    #region Update
    [Fact]
    public async Task An_update_changes_the_customer_and_saves()
    {
        var handler = new UpdateCustomerCommandHandler(_repository, _unitOfWork, _clock, SystemCaller.Instance);

        var result = await handler.Handle(ValidUpdate(_customer.Id), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal("Grace", _customer.Name.FirstName);
        Assert.Equal(new DateOnly(1985, 12, 9), _customer.DateOfBirth.Value);
        Assert.IsType<CustomerUpdatedDomainEvent>(Assert.Single(_customer.DomainEvents));
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task An_update_of_an_unknown_customer_is_not_found_and_saves_nothing()
    {
        var handler = new UpdateCustomerCommandHandler(_repository, _unitOfWork, _clock, SystemCaller.Instance);

        var result = await handler.Handle(ValidUpdate(Guid.NewGuid()), CancellationToken.None);

        Assert.Equal(ResultStatus.NotFound, result.Status);
        await _unitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task An_update_that_breaks_a_value_rule_throws_and_changes_nothing()
    {
        var handler = new UpdateCustomerCommandHandler(_repository, _unitOfWork, _clock, SystemCaller.Instance);
        var command = ValidUpdate(_customer.Id);
        command.Dob = Now.UtcDateTime.AddDays(1);

        await Assert.ThrowsAsync<DomainException>(() => handler.Handle(command, CancellationToken.None));

        Assert.Equal("Ada", _customer.Name.FirstName);
        await _unitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task Updating_a_deleted_customer_is_a_conflict()
    {
        _customer.Delete(_clock);
        var handler = new UpdateCustomerCommandHandler(_repository, _unitOfWork, _clock, SystemCaller.Instance);

        var result = await handler.Handle(ValidUpdate(_customer.Id), CancellationToken.None);

        Assert.Equal(ResultStatus.Conflict, result.Status);
        await _unitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }
    #endregion

    #region Verify and reject
    [Fact]
    public async Task A_pending_customer_is_verified_and_saved()
    {
        var handler = new VerifyCustomerCommandHandler(_repository, _unitOfWork, _clock);

        var result = await handler.Handle(new VerifyCustomerCommand(_customer.Id), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal(KYCStatus.Verified, _customer.Status);
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Verifying_a_rejected_customer_is_a_conflict_with_the_domain_message()
    {
        _customer.Reject("No match", _clock);
        var handler = new VerifyCustomerCommandHandler(_repository, _unitOfWork, _clock);

        var result = await handler.Handle(new VerifyCustomerCommand(_customer.Id), CancellationToken.None);

        Assert.Equal(ResultStatus.Conflict, result.Status);
        Assert.Contains(result.Errors, error => error.Contains("pending"));
        await _unitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }

    [Fact]
    public async Task A_repeated_verify_succeeds_again_without_a_new_event()
    {
        var handler = new VerifyCustomerCommandHandler(_repository, _unitOfWork, _clock);
        await handler.Handle(new VerifyCustomerCommand(_customer.Id), CancellationToken.None);
        _customer.ClearDomainEvents();

        var again = await handler.Handle(new VerifyCustomerCommand(_customer.Id), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, again.Status);
        Assert.Equal(KYCStatus.Verified, _customer.Status);
        Assert.Empty(_customer.DomainEvents);
    }

    [Fact]
    public async Task A_repeated_reject_with_the_same_reason_succeeds_again_and_another_reason_is_a_conflict()
    {
        var handler = new RejectCustomerCommandHandler(_repository, _unitOfWork, _clock);
        await handler.Handle(new RejectCustomerCommand(_customer.Id, "No match"), CancellationToken.None);
        _customer.ClearDomainEvents();

        var again = await handler.Handle(new RejectCustomerCommand(_customer.Id, "No match"), CancellationToken.None);
        var other = await handler.Handle(new RejectCustomerCommand(_customer.Id, "Expired document"), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, again.Status);
        Assert.Equal(ResultStatus.Conflict, other.Status);
        Assert.Equal("No match", _customer.RejectionReason);
        Assert.Empty(_customer.DomainEvents);
    }

    [Fact]
    public async Task A_repeated_update_with_the_same_details_does_not_reset_a_verified_customer_or_raise_an_event()
    {
        var update = new UpdateCustomerCommandHandler(_repository, _unitOfWork, _clock, SystemCaller.Instance);
        await update.Handle(ValidUpdate(_customer.Id), CancellationToken.None);
        _customer.Verify(_clock);
        _customer.ClearDomainEvents();

        var again = await update.Handle(ValidUpdate(_customer.Id), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, again.Status);
        Assert.Equal(KYCStatus.Verified, _customer.Status);
        Assert.Empty(_customer.DomainEvents);
    }

    [Fact]
    public async Task Verifying_an_unknown_customer_is_not_found()
    {
        var handler = new VerifyCustomerCommandHandler(_repository, _unitOfWork, _clock);

        var result = await handler.Handle(new VerifyCustomerCommand(Guid.NewGuid()), CancellationToken.None);

        Assert.Equal(ResultStatus.NotFound, result.Status);
    }

    [Fact]
    public async Task A_pending_customer_is_rejected_with_the_reason()
    {
        var handler = new RejectCustomerCommandHandler(_repository, _unitOfWork, _clock);

        var result = await handler.Handle(new RejectCustomerCommand(_customer.Id, "No match"), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.Equal(KYCStatus.Rejected, _customer.Status);
        Assert.Equal("No match", _customer.RejectionReason);
    }

    [Fact]
    public async Task A_rejection_without_a_reason_is_a_conflict()
    {
        var handler = new RejectCustomerCommandHandler(_repository, _unitOfWork, _clock);

        var result = await handler.Handle(new RejectCustomerCommand(_customer.Id, " "), CancellationToken.None);

        Assert.Equal(ResultStatus.Conflict, result.Status);
        Assert.Equal(KYCStatus.Pending, _customer.Status);
    }

    [Fact]
    public async Task When_saving_fails_the_result_is_an_error()
    {
        _unitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>()).Returns(false);
        var handler = new VerifyCustomerCommandHandler(_repository, _unitOfWork, _clock);

        var result = await handler.Handle(new VerifyCustomerCommand(_customer.Id), CancellationToken.None);

        Assert.Equal(ResultStatus.Error, result.Status);
    }

    [Fact]
    public async Task A_change_that_meets_a_concurrent_change_of_the_customer_is_a_conflict()
    {
        _unitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>())
            .Returns<bool>(_ => throw new ConcurrencyConflictException());
        var handler = new VerifyCustomerCommandHandler(_repository, _unitOfWork, _clock);

        var result = await handler.Handle(new VerifyCustomerCommand(_customer.Id), CancellationToken.None);

        Assert.Equal(ResultStatus.Conflict, result.Status);
        Assert.Contains(ConcurrencyConflictException.DefaultMessage, result.Errors);
    }
    #endregion

    #region Delete
    [Fact]
    public async Task A_customer_is_deleted_and_saved()
    {
        _repository.GetByIdIncludingDeletedAsync(_customer.Id, Arg.Any<CancellationToken>()).Returns(_customer);
        var handler = new DeleteCustomerCommandHandler(_repository, _unitOfWork, _clock);

        var result = await handler.Handle(new DeleteCustomerCommand(_customer.Id), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.True(_customer.IsDeleted);
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Deleting_an_unknown_customer_is_not_found()
    {
        var handler = new DeleteCustomerCommandHandler(_repository, _unitOfWork, _clock);

        var result = await handler.Handle(new DeleteCustomerCommand(Guid.NewGuid()), CancellationToken.None);

        Assert.Equal(ResultStatus.NotFound, result.Status);
    }

    [Fact]
    public async Task A_repeated_delete_succeeds_again_without_a_new_event()
    {
        _repository.GetByIdIncludingDeletedAsync(_customer.Id, Arg.Any<CancellationToken>()).Returns(_customer);
        var handler = new DeleteCustomerCommandHandler(_repository, _unitOfWork, _clock);
        await handler.Handle(new DeleteCustomerCommand(_customer.Id), CancellationToken.None);
        _customer.ClearDomainEvents();

        var again = await handler.Handle(new DeleteCustomerCommand(_customer.Id), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, again.Status);
        Assert.True(_customer.IsDeleted);
        Assert.Empty(_customer.DomainEvents);
    }
    #endregion
}
