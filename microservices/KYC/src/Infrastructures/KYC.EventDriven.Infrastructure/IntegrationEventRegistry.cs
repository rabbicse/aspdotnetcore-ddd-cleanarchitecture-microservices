using KYC.Application.Abstractions;
using System.Reflection;
using System.Text.RegularExpressions;

namespace KYC.EventDriven.Infrastructure;

/// <summary>
/// Maps integration event wire names to CLR types and back. A service registers the events it publishes
/// and the events it consumes.
/// </summary>
public sealed partial class IntegrationEventRegistry
{
    private readonly Dictionary<string, Type> _byName = new(StringComparer.Ordinal);
    private readonly Dictionary<Type, string> _byType = [];

    /// <summary>Every registered wire name.</summary>
    public IReadOnlyCollection<string> Names => _byName.Keys;

    /// <summary>Registers <typeparamref name="TEvent"/> under the name in its <see cref="IntegrationEventNameAttribute"/>.</summary>
    public IntegrationEventRegistry Register<TEvent>() where TEvent : IntegrationEvent => Register(typeof(TEvent));

    /// <summary>Registers <paramref name="eventType"/> under the name in its <see cref="IntegrationEventNameAttribute"/>.</summary>
    /// <exception cref="InvalidOperationException">
    /// The type has no name, the name is malformed, or another type already uses it.
    /// </exception>
    public IntegrationEventRegistry Register(Type eventType)
    {
        ArgumentNullException.ThrowIfNull(eventType);

        if (!typeof(IntegrationEvent).IsAssignableFrom(eventType) || eventType.IsAbstract)
        {
            throw new InvalidOperationException($"{eventType.Name} is not a concrete {nameof(IntegrationEvent)}.");
        }

        var name = eventType.GetCustomAttribute<IntegrationEventNameAttribute>()?.Name
            ?? throw new InvalidOperationException(
                $"{eventType.Name} needs an [{nameof(IntegrationEventNameAttribute).Replace("Attribute", string.Empty)}(\"service.event.v1\")]: " +
                "the wire name is part of the contract and must not depend on the CLR type name.");

        if (!IsValidName(name))
        {
            throw new InvalidOperationException(
                $"'{name}' is not a valid event name. Use '{{service}}.{{event-in-kebab-case}}.v{{version}}', for example 'kyc.customer-verified.v1'.");
        }

        if (_byName.TryGetValue(name, out var existing))
        {
            if (existing == eventType)
            {
                return this;
            }

            throw new InvalidOperationException($"The event name '{name}' is used by both {existing.Name} and {eventType.Name}.");
        }

        _byName.Add(name, eventType);
        _byType.Add(eventType, name);
        return this;
    }

    /// <summary>Registers every concrete, named integration event in <paramref name="assembly"/>.</summary>
    public IntegrationEventRegistry RegisterFromAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        foreach (var type in assembly.GetTypes().Where(type =>
                     !type.IsAbstract && typeof(IntegrationEvent).IsAssignableFrom(type)
                     && type.GetCustomAttribute<IntegrationEventNameAttribute>() is not null))
        {
            Register(type);
        }

        return this;
    }

    /// <summary>The wire name of <paramref name="eventType"/>.</summary>
    /// <exception cref="InvalidOperationException">The type was not registered.</exception>
    public string GetName(Type eventType) =>
        _byType.TryGetValue(eventType, out var name)
            ? name
            : throw new InvalidOperationException(
                $"{eventType.Name} is not registered. Register it in AddEventDrivenInfrastructureServices.");

    /// <summary>Finds the CLR type for a wire name, or <see langword="false"/> if this service does not know the event.</summary>
    public bool TryGetType(string name, out Type? eventType) => _byName.TryGetValue(name, out eventType);

    /// <summary>Whether <paramref name="name"/> follows <c>{service}.{event-in-kebab-case}.v{version}</c>.</summary>
    public static bool IsValidName(string? name) => name is not null && NamePattern().IsMatch(name);

    [GeneratedRegex(@"^[a-z0-9]+(-[a-z0-9]+)*(\.[a-z0-9]+(-[a-z0-9]+)*)+\.v[1-9][0-9]*$")]
    private static partial Regex NamePattern();
}
