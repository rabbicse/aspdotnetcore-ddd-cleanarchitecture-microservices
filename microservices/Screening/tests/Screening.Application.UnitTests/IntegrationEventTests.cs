using System.Text.Json;
using Mehedi.EventBus;
using Mehedi.Mediator;
using NSubstitute;
using Screening.Application.IntegrationEvents;
using Screening.Application.IntegrationEvents.Consumed;
using Screening.Application.UseCases.Screenings.Commands;
using Screening.Application.UseCases.Screenings.DTOs;
using Screening.Domain.ScreeningChecks;
using Screening.Domain.ScreeningChecks.Events;

namespace Screening.Application.UnitTests;

public class IntegrationEventMapperTests
{
    private static readonly DateTime Now = FixedTimeProvider.Default.UtcDateTime;
    private readonly ScreeningIntegrationEventMapper _mapper = new();

    [Fact]
    public void A_cleared_customer_is_published_keyed_by_customer()
    {
        var screeningId = Guid.NewGuid();
        var customerId = Guid.NewGuid();

        var outgoing = _mapper.Map(new CustomerScreenedDomainEvent(screeningId, customerId, ScreeningStatus.Cleared, null, Now));

        Assert.NotNull(outgoing);
        Assert.Equal(ScreeningTopics.Results, outgoing.Topic);
        Assert.Equal(customerId.ToString(), outgoing.Key);
        var cleared = Assert.IsType<CustomerClearedIntegrationEvent>(outgoing.Event);
        Assert.Equal(screeningId, cleared.ScreeningId);
        Assert.Equal(customerId, cleared.CustomerId);
        Assert.Equal(Now, cleared.OccurredOnUtc);
        Assert.Equal(screeningId, cleared.EventId); // stable: a re-sent result has the same event id
    }

    [Fact]
    public void A_flagged_customer_carries_the_reason_code_only()
    {
        var customerId = Guid.NewGuid();

        var outgoing = _mapper.Map(new CustomerScreenedDomainEvent(
            Guid.NewGuid(), customerId, ScreeningStatus.Flagged, ReasonCodes.SanctionsMatch, Now));

        var flagged = Assert.IsType<CustomerFlaggedIntegrationEvent>(outgoing!.Event);
        Assert.Equal("sanctions-match", flagged.ReasonCode);
        Assert.Equal(customerId.ToString(), outgoing.Key);

        // The payload's fields are exactly the contract's (docs/events.md), plus the base class's id and time.
        var json = JsonSerializer.SerializeToElement<object>(flagged, JsonSerializerOptions.Web);
        Assert.Equal(
            ["customerId", "eventId", "occurredOnUtc", "reasonCode", "screeningId"],
            json.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(ScreeningStatus.Cleared, null, typeof(TransferClearedIntegrationEvent))]
    [InlineData(ScreeningStatus.Flagged, ReasonCodes.AmountOverLimit, typeof(TransferFlaggedIntegrationEvent))]
    [InlineData(ScreeningStatus.Flagged, ReasonCodes.RecipientFlagged, typeof(TransferFlaggedIntegrationEvent))]
    public void A_screened_transfer_is_published_keyed_by_transfer(ScreeningStatus status, string? reasonCode, Type expected)
    {
        var transferId = Guid.NewGuid();
        var screeningId = Guid.CreateVersion7();

        var outgoing = _mapper.Map(new TransferScreenedDomainEvent(screeningId, transferId, status, reasonCode, Now));

        Assert.NotNull(outgoing);
        Assert.Equal(ScreeningTopics.Results, outgoing.Topic);
        Assert.Equal(transferId.ToString(), outgoing.Key);
        Assert.IsType(expected, outgoing.Event);
        Assert.Equal(screeningId, outgoing.Event.EventId);
        Assert.Equal(Now, outgoing.Event.OccurredOnUtc);
        if (outgoing.Event is TransferFlaggedIntegrationEvent flagged)
        {
            Assert.Equal(reasonCode, flagged.ReasonCode);
        }
    }

    [Fact]
    public void Keys_are_lower_case_uuids()
    {
        var customerId = Guid.Parse("6B1D2C8E-0F4A-4C3E-9A51-2F7D1E0B9C44");

        var outgoing = _mapper.Map(new CustomerScreenedDomainEvent(Guid.NewGuid(), customerId, ScreeningStatus.Cleared, null, Now));

        Assert.Equal("6b1d2c8e-0f4a-4c3e-9a51-2f7d1e0b9c44", outgoing!.Key);
    }
}

public class ConsumerTests
{
    private readonly ISender _sender = Substitute.For<ISender>();

    private static ConsumeContext Context(IntegrationEvent @event, string eventName) => new()
    {
        Message = new IncomingMessage("topic", "key", "{}"u8.ToArray(), new Dictionary<string, string>()),
        ConsumerName = "screening",
        EventName = eventName,
        Event = @event,
        Services = Substitute.For<IServiceProvider>(),
    };

    [Fact]
    public async Task A_created_customer_is_screened_under_the_event_id()
    {
        var @event = new CustomerCreatedIntegrationEvent(Guid.NewGuid(), "Rahim", "Uddin", "Pending");

        await new CustomerScreeningConsumer(_sender).HandleAsync(@event, Context(@event, "kyc.customer-created.v1"), CancellationToken.None);

        await _sender.Received(1).Send(
            new ScreenCustomerCommand(@event.CustomerId, "Rahim", "Uddin", @event.EventId, @event.OccurredOnUtc),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task An_updated_customer_is_screened_again()
    {
        var @event = new CustomerUpdatedIntegrationEvent(Guid.NewGuid(), "Ivan", "Sanctioned", "Pending");

        await new CustomerScreeningConsumer(_sender).HandleAsync(@event, Context(@event, "kyc.customer-updated.v1"), CancellationToken.None);

        await _sender.Received(1).Send(
            new ScreenCustomerCommand(@event.CustomerId, "Ivan", "Sanctioned", @event.EventId, @event.OccurredOnUtc),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_transfer_screening_request_is_screened()
    {
        var @event = new TransferScreeningRequestedIntegrationEvent(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 250_000, "BDT");

        await new TransferScreeningConsumer(_sender).HandleAsync(
            @event, Context(@event, "wallet.transfer-screening-requested.v1"), CancellationToken.None);

        await _sender.Received(1).Send(
            new ScreenTransferCommand(@event.TransferId, @event.SenderCustomerId, @event.RecipientCustomerId, 250_000, "BDT",
                @event.EventId, @event.OccurredOnUtc),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_failure_propagates_so_the_consumer_retries()
    {
        _sender.Send(Arg.Any<ScreenTransferCommand>(), Arg.Any<CancellationToken>())
            .Returns<Task<ScreeningOutcome>>(_ => throw new TimeoutException());
        var @event = new TransferScreeningRequestedIntegrationEvent(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, "BDT");

        await Assert.ThrowsAsync<TimeoutException>(() => new TransferScreeningConsumer(_sender).HandleAsync(
            @event, Context(@event, "wallet.transfer-screening-requested.v1"), CancellationToken.None));
    }
}
