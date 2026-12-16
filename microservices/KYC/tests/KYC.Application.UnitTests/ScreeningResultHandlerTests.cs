using KYC.Application.UnitTests.Support;
using KYC.Application.UseCases.Screening;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.Aggregates.CustomerAggregate.Events;
using KYC.Domain.Enums;
using KYC.Domain.SeedWork;
using KYC.Domain.ValueObjects;
using Mehedi.EventBus;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace KYC.Application.UnitTests;

/// <summary>Screening's customer results drive the KYC decision; results that no longer apply change nothing.</summary>
public class ScreeningResultHandlerTests
{
    // The customer registers at 12:00; Screening answers a minute later unless a test says otherwise.
    private static readonly DateTimeOffset RegisteredAt = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTime ScreenedAt = RegisteredAt.AddMinutes(1).UtcDateTime;

    private readonly MutableClock _clock = new(RegisteredAt);
    private readonly ICustomerRepository _repository = Substitute.For<ICustomerRepository>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly Customer _customer;
    private readonly ScreeningResultHandler _handler;

    public ScreeningResultHandlerTests()
    {
        _customer = Customer.Register(
            PersonName.Create("Ada", "Lovelace"), DateOfBirth.Create(new DateOnly(1990, 5, 17), _clock), null, _clock);
        _customer.ClearDomainEvents();
        _repository.GetByIdAsync(_customer.Id, Arg.Any<CancellationToken>()).Returns(_customer);
        _unitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>()).Returns(true);
        _clock.Now = RegisteredAt.AddMinutes(2); // when KYC handles the result

        _handler = new ScreeningResultHandler(
            _repository, _unitOfWork, _clock, NullLogger<ScreeningResultHandler>.Instance);
    }

    private static ConsumeContext Context(IntegrationEvent @event, string? occurredOnHeader = null)
    {
        var headers = new Dictionary<string, string> { [EventHeaders.EventName] = "screening.test.v1" };
        if (occurredOnHeader is not null)
        {
            headers[EventHeaders.OccurredOn] = occurredOnHeader;
        }

        return new ConsumeContext
        {
            Message = new IncomingMessage(ScreeningTopics.Results, @event.EventId.ToString(), ReadOnlyMemory<byte>.Empty, headers),
            ConsumerName = "kyc-screening",
            EventName = "screening.test.v1",
            Event = @event,
            Services = Substitute.For<IServiceProvider>(),
        };
    }

    private CustomerClearedIntegrationEvent Cleared(DateTime? screenedAt = null) =>
        new(Guid.NewGuid(), _customer.Id) { OccurredOnUtc = screenedAt ?? ScreenedAt };

    private CustomerFlaggedIntegrationEvent Flagged(string reasonCode = ScreeningReasons.SanctionsMatch, DateTime? screenedAt = null) =>
        new(Guid.NewGuid(), _customer.Id, reasonCode) { OccurredOnUtc = screenedAt ?? ScreenedAt };

    private Task HandleAsync(CustomerClearedIntegrationEvent @event) => _handler.HandleAsync(@event, Context(@event), CancellationToken.None);

    private Task HandleAsync(CustomerFlaggedIntegrationEvent @event) => _handler.HandleAsync(@event, Context(@event), CancellationToken.None);

    private Task NothingWasSaved() => _unitOfWork.DidNotReceiveWithAnyArgs().SaveChangesAsync(default);

    [Fact]
    public async Task Cleared_verifies_a_pending_customer_and_saves_through_the_unit_of_work()
    {
        await HandleAsync(Cleared());

        Assert.Equal(KYCStatus.Verified, _customer.Status);
        Assert.IsType<CustomerVerifiedDomainEvent>(Assert.Single(_customer.DomainEvents));
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Flagged_rejects_a_pending_customer_with_a_reason_derived_from_the_code()
    {
        await HandleAsync(Flagged());

        Assert.Equal(KYCStatus.Rejected, _customer.Status);
        Assert.Equal("Failed sanctions screening", _customer.RejectionReason);
        Assert.IsType<CustomerRejectedDomainEvent>(Assert.Single(_customer.DomainEvents));
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task An_unknown_reason_code_still_rejects_and_names_the_code()
    {
        await HandleAsync(Flagged("pep-match"));

        Assert.Equal(KYCStatus.Rejected, _customer.Status);
        Assert.Equal("Failed screening (pep-match)", _customer.RejectionReason);
    }

    [Fact]
    public async Task A_result_for_an_unknown_or_deleted_customer_is_ignored()
    {
        var @event = new CustomerClearedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid()) { OccurredOnUtc = ScreenedAt };

        await _handler.HandleAsync(@event, Context(@event), CancellationToken.None);

        await NothingWasSaved();
    }

    [Fact]
    public async Task A_repeated_result_for_a_customer_already_in_that_state_is_a_no_op()
    {
        await HandleAsync(Cleared());
        _customer.ClearDomainEvents();
        _unitOfWork.ClearReceivedCalls();

        await HandleAsync(Cleared());

        Assert.Equal(KYCStatus.Verified, _customer.Status);
        Assert.Empty(_customer.DomainEvents);
        await NothingWasSaved();
    }

    [Fact]
    public async Task A_result_for_a_customer_an_operator_already_decided_is_a_no_op()
    {
        _customer.Reject("Documents do not match", _clock);
        _customer.ClearDomainEvents();

        await HandleAsync(Cleared());

        Assert.Equal(KYCStatus.Rejected, _customer.Status);
        Assert.Equal("Documents do not match", _customer.RejectionReason);
        await NothingWasSaved();
    }

    [Fact]
    public async Task A_stale_result_about_details_changed_since_the_screening_is_a_no_op()
    {
        // Updated at 12:05, after the screening at 12:01: the result was about the old name.
        _clock.Now = RegisteredAt.AddMinutes(5);
        _customer.UpdateDetails(PersonName.Create("Ada", "Byron"), _customer.DateOfBirth, null, _clock);
        _customer.ClearDomainEvents();

        await HandleAsync(Flagged());

        Assert.Equal(KYCStatus.Pending, _customer.Status);
        await NothingWasSaved();
    }

    [Fact]
    public async Task A_result_about_the_current_details_after_an_update_applies()
    {
        _clock.Now = RegisteredAt.AddMinutes(5);
        _customer.UpdateDetails(PersonName.Create("Ada", "Byron"), _customer.DateOfBirth, null, _clock);
        _customer.ClearDomainEvents();

        await HandleAsync(Cleared(RegisteredAt.AddMinutes(6).UtcDateTime));

        Assert.Equal(KYCStatus.Verified, _customer.Status);
    }

    [Fact]
    public async Task The_occurred_on_header_decides_staleness_over_the_payload_time()
    {
        _clock.Now = RegisteredAt.AddMinutes(5);
        _customer.UpdateDetails(PersonName.Create("Ada", "Byron"), _customer.DateOfBirth, null, _clock);
        _customer.ClearDomainEvents();

        // The payload says "after the update", the authoritative header says "before": stale.
        var @event = Cleared(RegisteredAt.AddMinutes(6).UtcDateTime);
        await _handler.HandleAsync(@event, Context(@event, "2026-12-16T12:01:00.0000000Z"), CancellationToken.None);

        Assert.Equal(KYCStatus.Pending, _customer.Status);
        await NothingWasSaved();
    }

    [Fact]
    public async Task A_rule_the_domain_refuses_is_acknowledged_not_retried()
    {
        // A deleted aggregate handed out anyway: Verify throws a DomainException, which must not escape.
        _customer.Delete(_clock);
        _customer.ClearDomainEvents();

        var exception = await Record.ExceptionAsync(() => HandleAsync(Cleared()));

        Assert.Null(exception);
        await NothingWasSaved();
    }

    [Fact]
    public async Task An_infrastructure_failure_propagates_so_the_consumer_retries()
    {
        _unitOfWork.SaveChangesAsync(Arg.Any<CancellationToken>()).Returns(Task.FromException<bool>(new TimeoutException("database down")));

        await Assert.ThrowsAsync<TimeoutException>(() => HandleAsync(Cleared()));
    }

    [Theory]
    [InlineData("sanctions-match", "Failed sanctions screening")]
    [InlineData("SANCTIONS-MATCH", "Failed sanctions screening")]
    [InlineData("", "Failed screening")]
    [InlineData(null, "Failed screening")]
    [InlineData("amount-over-limit", "Failed screening (amount-over-limit)")]
    public void Reason_codes_become_rejection_reasons(string? code, string expected) =>
        Assert.Equal(expected, ScreeningReasons.ToRejectionReason(code));

    [Fact]
    public void A_very_long_reason_code_is_cut_so_the_reason_fits_the_aggregate()
    {
        var reason = ScreeningReasons.ToRejectionReason(new string('x', 1000));

        Assert.True(reason.Length <= Customer.MaxRejectionReasonLength);
    }

    [Fact]
    public void Without_a_readable_header_the_payload_time_is_used()
    {
        var @event = Cleared(ScreenedAt);

        Assert.Equal(ScreenedAt, ScreeningResultHandler.ScreenedAt(@event, Context(@event, "not-a-time")));
        Assert.Equal(ScreenedAt, ScreeningResultHandler.ScreenedAt(@event, context: null));
        Assert.Equal(DateTimeKind.Utc, ScreeningResultHandler.ScreenedAt(@event, null).Kind);
    }

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
