using KYC.Application.Abstractions.Idempotency;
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
    private readonly InMemoryIdempotencyStore _idempotency = new();
    private readonly List<Customer> _saved = [];
    private CreateCustomerCommandHandler _handler;

    /// <summary>The customer the handler handed to the repository, if any.</summary>
    private Customer? _addedCustomer;

    public CreateCustomerCommandHandlerTests()
    {
        _repository.AddAsync(Arg.Any<Customer>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            _addedCustomer = call.Arg<Customer>();
            return Task.CompletedTask;
        });
        _repository.ExistsForOwnerAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
            Task.FromResult(_saved.Any(customer => customer.OwnerId == call.Arg<string>())));

        // Like the real unit of work: the customer and the idempotency record commit together, or neither does.
        _unitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            _idempotency.Commit();
            _saved.Add(_addedCustomer!);
            return Task.FromResult(true);
        });

        _handler = Handler(SystemCaller.Instance);
    }

    private CreateCustomerCommandHandler Handler(ICurrentCaller caller) => new(
        _repository,
        _unitOfWork,
        _idempotency,
        NullLogger<CreateCustomerCommandHandler>.Instance,
        new FixedTimeProvider(Now),
        caller);

    private static CreateCustomerCommand WithKey(string key, string firstName = "Ada")
    {
        var command = ValidCommand();
        command.FirstName = firstName;
        command.IdempotencyKey = key;
        return command;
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
        Assert.Equal(IdempotentOutcome.Created, result.Value.Outcome);
        Assert.Equal(_addedCustomer.Id, result.Value.Body!.Id);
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

    [Fact]
    public async Task Without_a_key_nothing_is_remembered()
    {
        await _handler.Handle(ValidCommand(), CancellationToken.None);

        Assert.Empty(_idempotency.Records);
    }

    [Fact]
    public async Task The_same_key_and_details_replay_the_first_answer_and_register_nobody_twice()
    {
        var first = await _handler.Handle(WithKey("signup-1"), CancellationToken.None);
        var again = await _handler.Handle(WithKey("signup-1"), CancellationToken.None);

        Assert.Equal(IdempotentOutcome.Created, first.Value.Outcome);
        Assert.Equal(IdempotentOutcome.Replayed, again.Value.Outcome);
        Assert.Equal(first.Value.Body!.Id, again.Value.Body!.Id);
        Assert.Single(_saved);
        await _repository.Received(1).AddAsync(Arg.Any<Customer>(), Arg.Any<CancellationToken>());
        var stored = Assert.Single(_idempotency.Records.Values);
        Assert.Equal(CreateCustomerCommand.Operation, stored.Operation);
        Assert.Equal(201, stored.StatusCode);
        Assert.DoesNotContain("signup-1", stored.Key, StringComparison.Ordinal);
        Assert.DoesNotContain("Ada", stored.ResponseBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_same_key_with_other_details_is_refused_and_registers_nobody()
    {
        await _handler.Handle(WithKey("signup-2"), CancellationToken.None);

        var reused = await _handler.Handle(WithKey("signup-2", firstName: "Grace"), CancellationToken.None);

        Assert.Equal(ResultStatus.Ok, reused.Status);
        Assert.Equal(IdempotentOutcome.KeyReused, reused.Value.Outcome);
        Assert.Single(_saved);
    }

    [Fact]
    public async Task Keys_are_scoped_to_the_owner()
    {
        var ada = await Handler(TestCaller.Customer("u1")).Handle(WithKey("signup"), CancellationToken.None);
        var grace = await Handler(TestCaller.Customer("u2")).Handle(WithKey("signup", firstName: "Grace"), CancellationToken.None);

        Assert.Equal(IdempotentOutcome.Created, ada.Value.Outcome);
        Assert.Equal(IdempotentOutcome.Created, grace.Value.Outcome);
        Assert.NotEqual(ada.Value.Body!.Id, grace.Value.Body!.Id);
    }

    [Fact]
    public async Task A_retry_by_a_user_who_registered_with_the_key_is_a_replay_not_a_conflict()
    {
        var handler = Handler(TestCaller.Customer("u1"));
        var first = await handler.Handle(WithKey("signup-3"), CancellationToken.None);

        var retry = await handler.Handle(WithKey("signup-3"), CancellationToken.None);
        var withoutKey = await handler.Handle(ValidCommand(), CancellationToken.None);

        Assert.Equal(IdempotentOutcome.Replayed, retry.Value.Outcome);
        Assert.Equal(first.Value.Body!.Id, retry.Value.Body!.Id);
        Assert.Equal(ResultStatus.Conflict, withoutKey.Status);
    }

    [Fact]
    public async Task A_request_whose_key_another_request_stored_first_is_a_conflict_and_saves_nothing()
    {
        // The other request (same key) commits between this one's lookup and its save.
        _unitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            foreach (var record in IdempotencyKeysOf(WithKey("signup-4")))
            {
                _idempotency.Records[record] = new IdempotencyRecord(record, "customers.create", "other", 201, "{}", Now.UtcDateTime);
            }

            _idempotency.Commit();
            return Task.FromResult(true);
        });

        var result = await _handler.Handle(WithKey("signup-4"), CancellationToken.None);

        Assert.Equal(ResultStatus.Conflict, result.Status);
        Assert.Contains("in progress", string.Join(" ", result.Errors), StringComparison.Ordinal);
        Assert.Empty(_saved);
    }

    [Fact]
    public async Task A_registration_the_store_refuses_for_an_owner_with_a_customer_is_the_one_customer_per_user_conflict()
    {
        // Another registration of the same user (another key) committed between the check and this save; the store's
        // unique owner index refuses it.
        _unitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>())
            .Returns<bool>(_ => throw new OwnerAlreadyHasCustomerException());

        var result = await _handler.Handle(WithKey("signup-5"), CancellationToken.None);

        Assert.Equal(ResultStatus.Conflict, result.Status);
        Assert.Contains(CreateCustomerCommandHandler.AlreadyHasCustomer, result.Errors);
        Assert.Empty(_saved);
    }

    [Fact]
    public async Task A_keyed_registration_takes_the_id_derived_from_the_key_and_one_without_a_key_a_new_one()
    {
        var keyed = await _handler.Handle(WithKey("signup-6"), CancellationToken.None);
        var unkeyed = await _handler.Handle(ValidCommand(), CancellationToken.None);

        var context = IdempotencyKeys.For(CreateCustomerCommand.Operation, null, "signup-6", new { })!; // the id depends on the key only
        Assert.Equal(IdempotencyKeys.DeriveId(context, CreateCustomerCommand.Operation), keyed.Value.Body!.Id);
        Assert.NotEqual(keyed.Value.Body!.Id, unkeyed.Value.Body!.Id);
    }

    [Fact]
    public async Task A_key_whose_record_expired_registers_under_a_new_id_not_on_the_old_stream()
    {
        var context = IdempotencyKeys.For(CreateCustomerCommand.Operation, null, "signup-7", new { })!;
        var derived = IdempotencyKeys.DeriveId(context, CreateCustomerCommand.Operation);
        // The key's customer exists, but its record is gone (past the key lifetime).
        var existing = Customer.Register(
            Domain.ValueObjects.PersonName.Create("Ada", "Lovelace"),
            Domain.ValueObjects.DateOfBirth.Create(new DateOnly(1990, 5, 17), new FixedTimeProvider(Now)), null,
            new FixedTimeProvider(Now), id: derived);
        _repository.GetByIdIncludingDeletedAsync(derived, Arg.Any<CancellationToken>()).Returns(existing);

        var result = await _handler.Handle(WithKey("signup-7"), CancellationToken.None);

        Assert.Equal(IdempotentOutcome.Created, result.Value.Outcome);
        Assert.NotEqual(derived, result.Value.Body!.Id);
    }

    [Fact]
    public async Task A_registration_that_meets_a_concurrent_change_of_its_stream_is_a_conflict()
    {
        _unitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>())
            .Returns<bool>(_ => throw new ConcurrencyConflictException());

        var result = await _handler.Handle(WithKey("signup-8"), CancellationToken.None);

        Assert.Equal(ResultStatus.Conflict, result.Status);
        Assert.Empty(_saved);
    }

    private static IEnumerable<string> IdempotencyKeysOf(CreateCustomerCommand command) =>
        [IdempotencyKeys.For(CreateCustomerCommand.Operation, null, command.IdempotencyKey, new { })!.Key];
}
