using KYC.Application.Abstractions.Idempotency;
using System.Text.Json;
using FluentValidation;
using FluentValidation.Results;
using KYC.Application.Abstractions.Identity;
using KYC.Application.Abstractions.Jobs;
using KYC.Application.UnitTests.Support;
using KYC.Domain.Aggregates.CustomerAggregate;
using Microsoft.Extensions.Logging.Abstractions;
using KYC.Application.UseCases.Customers.Commands;
using KYC.Application.UseCases.Customers.DTOs;
using KYC.Application.UseCases.Customers.Jobs;
using KYC.Domain.SeedWork;
using Mehedi.Mediator;
using Mehedi.Application.SharedKernel.Responses;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace KYC.Application.UnitTests;

/// <summary>The queued registration maps use-case outcomes onto retry decisions.</summary>
public class CreateCustomerJobHandlerTests
{
    private static readonly JobContext Context = new(new JobId(Guid.CreateVersion7()), Attempt: 1, MaxAttempts: 5);

    private readonly ISender _sender = Substitute.For<ISender>();

    private static CreateCustomerJob Job() => new(new CreateCustomerCommand
    {
        FirstName = "Ada",
        LastName = "Lovelace",
        Dob = new DateTime(1990, 5, 17),
        CustomerAddress = new AddressRequest { City = "London" }
    });

    private void Returns(Result<IdempotentResponse<CreatedCustomerResponse>> result) =>
        _sender.Send(Arg.Any<CreateCustomerCommand>(), Arg.Any<CancellationToken>()).Returns(result);

    private Task<JobResult> RunAsync() => new CreateCustomerJobHandler(_sender).HandleAsync(Job(), Context, CancellationToken.None);

    [Fact]
    public async Task A_registered_customer_succeeds_with_its_id_as_the_result()
    {
        var id = Guid.NewGuid();
        Returns(Result<IdempotentResponse<CreatedCustomerResponse>>.Success(IdempotentResponse.Created(new CreatedCustomerResponse(id))));

        var result = await RunAsync();

        Assert.Equal(JobOutcome.Succeeded, result.Outcome);
        Assert.Equal(new CreateCustomerJobResult(id), result.Value);
    }

    [Fact]
    public async Task Invalid_input_fails_permanently_with_the_validation_messages()
    {
        _sender.Send(Arg.Any<CreateCustomerCommand>(), Arg.Any<CancellationToken>())
            .Throws(new ValidationException([new ValidationFailure("FirstName", "'First Name' must not be empty.")]));

        var result = await RunAsync();

        Assert.Equal(JobOutcome.PermanentFailure, result.Outcome);
        Assert.Equal("'First Name' must not be empty.", result.Error);
    }

    [Fact]
    public async Task A_broken_business_rule_fails_permanently()
    {
        _sender.Send(Arg.Any<CreateCustomerCommand>(), Arg.Any<CancellationToken>())
            .Throws(new DomainException("The date of birth cannot be in the future."));

        var result = await RunAsync();

        Assert.Equal(JobOutcome.PermanentFailure, result.Outcome);
        Assert.Equal("The date of birth cannot be in the future.", result.Error);
    }

    [Fact]
    public async Task A_conflict_fails_permanently()
    {
        Returns(Result<IdempotentResponse<CreatedCustomerResponse>>.Conflict("Already registered."));

        var result = await RunAsync();

        Assert.Equal(JobOutcome.PermanentFailure, result.Outcome);
    }

    [Fact]
    public async Task Not_found_fails_permanently()
    {
        Returns(Result<IdempotentResponse<CreatedCustomerResponse>>.NotFound("Missing."));

        var result = await RunAsync();

        Assert.Equal(JobOutcome.PermanentFailure, result.Outcome);
    }

    [Fact]
    public async Task A_failed_save_is_retried()
    {
        Returns(Result<IdempotentResponse<CreatedCustomerResponse>>.Error("The customer could not be saved."));

        var result = await RunAsync();

        Assert.Equal(JobOutcome.RetryableFailure, result.Outcome);
        Assert.Equal("The customer could not be saved.", result.Error);
    }

    [Fact]
    public async Task Infrastructure_exceptions_escape_so_the_worker_retries_them()
    {
        _sender.Send(Arg.Any<CreateCustomerCommand>(), Arg.Any<CancellationToken>())
            .Throws(new TimeoutException("SQL Server did not answer."));

        await Assert.ThrowsAsync<TimeoutException>(RunAsync);
    }

    [Fact]
    public async Task The_registration_carries_the_job_id_as_its_idempotency_key()
    {
        CreateCustomerCommand? sent = null;
        _sender.Send(Arg.Do<CreateCustomerCommand>(command => sent = command), Arg.Any<CancellationToken>())
            .Returns(Result<IdempotentResponse<CreatedCustomerResponse>>.Success(
                IdempotentResponse.Created(new CreatedCustomerResponse(Guid.NewGuid()))));

        await RunAsync();

        Assert.Equal($"job:{Context.JobId.Value:D}", sent?.IdempotencyKey);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("u1")]
    public async Task A_job_that_runs_again_registers_the_customer_once_and_succeeds_with_the_same_id(string? owner)
    {
        // The real use case behind the sender, with a unit of work that commits customer and key together.
        var repository = Substitute.For<ICustomerRepository>();
        var unitOfWork = Substitute.For<IUnitOfWork>();
        var idempotency = new InMemoryIdempotencyStore();
        var saved = new List<Customer>();
        Customer? added = null;
        repository.AddAsync(Arg.Do<Customer>(customer => added = customer), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        repository.ExistsForOwnerAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => saved.Any(customer => customer.OwnerId == call.Arg<string>()));
        unitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            idempotency.Commit();
            saved.Add(added!);
            return true;
        });
        var useCase = new CreateCustomerCommandHandler(
            repository, unitOfWork, idempotency, NullLogger<CreateCustomerCommandHandler>.Instance,
            new FixedTimeProvider(new DateTimeOffset(2026, 12, 17, 9, 0, 0, TimeSpan.Zero)), SystemCaller.Instance);
        _sender.Send(Arg.Any<CreateCustomerCommand>(), Arg.Any<CancellationToken>())
            .Returns(call => useCase.Handle(call.Arg<CreateCustomerCommand>(), CancellationToken.None));
        var handler = new CreateCustomerJobHandler(_sender);

        // The worker died after the first run committed: the lease expires and the same job runs again.
        var first = await handler.HandleAsync(Job() with { OwnerId = owner }, Context, CancellationToken.None);
        var rerun = await handler.HandleAsync(Job() with { OwnerId = owner }, Context with { Attempt = 2 }, CancellationToken.None);

        Assert.Equal(JobOutcome.Succeeded, first.Outcome);
        Assert.Equal(JobOutcome.Succeeded, rerun.Outcome);
        Assert.Equal(first.Value, rerun.Value);
        Assert.Single(saved);
    }
}

/// <summary>Job kinds are registered by name; payloads are plain JSON bound to the registered type only.</summary>
public class JobHandlerRegistrationTests
{
    [JobKind("tests.tagged.v1")]
    private sealed record Tagged(string Name);

    private sealed record Untagged(string Name);

    private sealed class TaggedHandler : IJobHandler<Tagged>
    {
        public Tagged? Received { get; private set; }

        public Task<JobResult> HandleAsync(Tagged payload, JobContext context, CancellationToken cancellationToken)
        {
            Received = payload;
            return Task.FromResult(JobResult.Succeeded());
        }
    }

    private sealed class UntaggedHandler : IJobHandler<Untagged>
    {
        public Task<JobResult> HandleAsync(Untagged payload, JobContext context, CancellationToken cancellationToken) =>
            Task.FromResult(JobResult.Succeeded());
    }

    [Fact]
    public void The_application_registers_the_create_customer_job()
    {
        var services = new ServiceCollection().AddApplications();

        var descriptor = Assert.Single(
            services.Where(service => service.ServiceType == typeof(JobHandlerDescriptor))
                .Select(service => (JobHandlerDescriptor)service.ImplementationInstance!));
        Assert.Equal("customers.create.v1", descriptor.Kind);
        Assert.Equal(typeof(CreateCustomerJob), descriptor.PayloadType);
        Assert.Contains(services, service => service.ServiceType == typeof(IJobHandler<CreateCustomerJob>));
    }

    [Fact]
    public void A_payload_without_a_job_kind_is_refused()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => new ServiceCollection().AddJobHandler<Untagged, UntaggedHandler>());

        Assert.Contains("JobKind", error.Message);
    }

    [Fact]
    public async Task The_invoker_deserializes_the_payload_and_runs_the_handler()
    {
        var handler = new TaggedHandler();
        var services = new ServiceCollection().AddJobHandler<Tagged, TaggedHandler>();
        services.AddSingleton<IJobHandler<Tagged>>(handler);
        await using var provider = services.BuildServiceProvider();
        var descriptor = provider.GetRequiredService<JobHandlerDescriptor>();

        var result = await descriptor.InvokeAsync(
            provider, """{"name":"Ada"}""", new JsonSerializerOptions(JsonSerializerDefaults.Web),
            new JobContext(new JobId(Guid.NewGuid()), 1, 3), CancellationToken.None);

        Assert.Equal(JobOutcome.Succeeded, result.Outcome);
        Assert.Equal(new Tagged("Ada"), handler.Received);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    public async Task A_payload_that_cannot_be_read_is_a_payload_error(string json)
    {
        var services = new ServiceCollection().AddJobHandler<Tagged, TaggedHandler>();
        await using var provider = services.BuildServiceProvider();
        var descriptor = provider.GetRequiredService<JobHandlerDescriptor>();

        await Assert.ThrowsAsync<JobPayloadException>(() => descriptor.InvokeAsync(
            provider, json, new JsonSerializerOptions(JsonSerializerDefaults.Web),
            new JobContext(new JobId(Guid.NewGuid()), 1, 3), CancellationToken.None));
    }
}
