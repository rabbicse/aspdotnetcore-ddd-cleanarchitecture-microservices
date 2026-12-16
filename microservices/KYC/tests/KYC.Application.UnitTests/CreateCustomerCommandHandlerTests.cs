using KYC.Application.Abstractions.Identity;
using KYC.Application.UnitTests.Support;
using KYC.Application.UseCases.Customers.Commands;
using KYC.Application.UseCases.Customers.DTOs;

using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.Aggregates.CustomerAggregate.Events;
using KYC.Domain.SeedWork;
using Mehedi.Application.SharedKernel.Enums;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace KYC.Application.UnitTests;

public class CreateCustomerCommandHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 28, 12, 0, 0, TimeSpan.Zero);

    private readonly ICustomerRepository _repository = Substitute.For<ICustomerRepository>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly CreateCustomerCommandHandler _handler;

    /// <summary>The customer the handler handed to the repository, if any.</summary>
    private Customer? _addedCustomer;

    public CreateCustomerCommandHandlerTests()
    {
        _repository.AddAsync(Arg.Any<Customer>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            _addedCustomer = call.Arg<Customer>();
            return Task.CompletedTask;
        });
        _unitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>()).Returns(true);

        _handler = new CreateCustomerCommandHandler(
            _repository,
            _unitOfWork,
            NullLogger<CreateCustomerCommandHandler>.Instance,
            new FixedTimeProvider(Now),
            SystemCaller.Instance);
    }

    private static CreateCustomerCommand ValidCommand() => new()
    {
        FirstName = "Ada",
        LastName = "Lovelace",
        Dob = new DateTime(1990, 5, 17),
        CustomerAddress = new AddressRequest
        {
            Street = "12 St James's Square",
            City = "London",
            State = "England",
            Country = "United Kingdom",
            ZipCode = "SW1Y 4JH"
        }
    };

    [Fact]
    public async Task A_valid_command_registers_the_customer_and_returns_its_id()
    {
        var result = await _handler.Handle(ValidCommand(), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.NotNull(_addedCustomer);
        Assert.Equal(_addedCustomer.Id, result.Value.Id);
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task The_customer_is_built_from_the_command()
    {
        await _handler.Handle(ValidCommand(), CancellationToken.None);

        Assert.NotNull(_addedCustomer);
        Assert.Equal("Ada", _addedCustomer.Name.FirstName);
        Assert.Equal("Lovelace", _addedCustomer.Name.LastName);
        Assert.Equal(new DateOnly(1990, 5, 17), _addedCustomer.DateOfBirth.Value);
        Assert.Equal("London", _addedCustomer.Address.City);
        Assert.Equal("SW1Y 4JH", _addedCustomer.Address.ZipCode);
    }

    [Fact]
    public async Task A_command_without_an_address_registers_a_customer_with_an_empty_address()
    {
        var command = ValidCommand();
        command.CustomerAddress = null;

        var result = await _handler.Handle(command, CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, result.Status);
        Assert.NotNull(_addedCustomer);
        Assert.True(_addedCustomer.Address.IsEmpty);
    }

    [Fact]
    public async Task The_customer_carries_a_created_domain_event_for_the_unit_of_work_to_dispatch()
    {
        await _handler.Handle(ValidCommand(), CancellationToken.None);

        Assert.NotNull(_addedCustomer);
        var domainEvent = Assert.IsType<CustomerCreatedDomainEvent>(Assert.Single(_addedCustomer.DomainEvents));
        Assert.Equal(_addedCustomer.Id, domainEvent.Id);
    }

    [Fact]
    public async Task When_saving_fails_the_result_is_an_error()
    {
        _unitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>()).Returns(false);

        var result = await _handler.Handle(ValidCommand(), CancellationToken.None);

        Assert.Equal(ResultStatus.Error, result.Status);
        Assert.NotEmpty(result.Errors);
    }

    [Fact]
    public async Task A_command_that_breaks_a_domain_rule_throws_and_persists_nothing()
    {
        // Normally the validation pipeline rejects this first; the domain is the last line of defence.
        var command = ValidCommand();
        command.Dob = Now.UtcDateTime.Date.AddDays(1);

        await Assert.ThrowsAsync<DomainException>(() => _handler.Handle(command, CancellationToken.None));

        await _unitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);
    }
}
