using KYC.Application.Abstractions;
using System.Text.Json;

namespace KYC.EventDriven.Infrastructure;

/// <summary>The JSON format of integration events on the wire (camelCase, case-insensitive on read).</summary>
public static class IntegrationEventSerializer
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static string Serialize(IntegrationEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);
        return JsonSerializer.Serialize(@event, @event.GetType(), Options);
    }

    /// <exception cref="JsonException">The payload is not a valid <paramref name="eventType"/>.</exception>
    public static IntegrationEvent Deserialize(Type eventType, string payload) =>
        (IntegrationEvent?)JsonSerializer.Deserialize(payload, eventType, Options)
        ?? throw new JsonException($"The payload is null, not a {eventType.Name}.");
}
