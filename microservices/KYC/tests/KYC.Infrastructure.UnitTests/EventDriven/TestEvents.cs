using KYC.Application.Abstractions;

namespace KYC.Infrastructure.UnitTests.EventDriven;

[IntegrationEventName("test.thing-happened.v1")]
public sealed record ThingHappened(Guid ThingId, string Label) : IntegrationEvent
{
    public override Guid GetPartitionKey() => ThingId;
}

[IntegrationEventName("test.other-thing.v1")]
public sealed record OtherThing(int Number) : IntegrationEvent;

public sealed record UnnamedEvent : IntegrationEvent;

[IntegrationEventName("BadName")]
public sealed record BadlyNamedEvent : IntegrationEvent;

[IntegrationEventName("test.thing-happened.v1")]
public sealed record DuplicateNameEvent : IntegrationEvent;
