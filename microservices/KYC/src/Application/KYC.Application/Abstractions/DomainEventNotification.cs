using KYC.Domain.SeedWork;
using MediatR;

namespace KYC.Application.Abstractions;

/// <summary>
/// Carries a domain event to the application's MediatR notification handlers.
/// </summary>
/// <remarks>
/// Domain events are plain objects that know nothing about MediatR. This envelope is how the application layer
/// delivers them: a handler subscribes with <c>INotificationHandler&lt;DomainEventNotification&lt;TEvent&gt;&gt;</c>.
/// </remarks>
public sealed record DomainEventNotification<TEvent>(TEvent DomainEvent) : INotification
    where TEvent : IDomainEvent;

/// <summary>Wraps domain events whose type is only known at run time.</summary>
public static class DomainEventNotification
{
    /// <summary>Wraps <paramref name="domainEvent"/> in a <see cref="DomainEventNotification{TEvent}"/> of its concrete type.</summary>
    public static INotification Wrap(IDomainEvent domainEvent)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        var notificationType = typeof(DomainEventNotification<>).MakeGenericType(domainEvent.GetType());
        return (INotification)Activator.CreateInstance(notificationType, domainEvent)!;
    }
}
