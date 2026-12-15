namespace KYC.Application.Abstractions;

/// <summary>
/// Records integration events to publish. <see cref="Add"/> only stages the event in the current unit of work:
/// it is stored when the unit of work commits, in the same database transaction as the business data, and a
/// relay publishes it afterwards. An event is therefore published if, and only if, the change committed.
/// </summary>
public interface IIntegrationEventOutbox
{
    void Add(IntegrationEvent integrationEvent);
}
