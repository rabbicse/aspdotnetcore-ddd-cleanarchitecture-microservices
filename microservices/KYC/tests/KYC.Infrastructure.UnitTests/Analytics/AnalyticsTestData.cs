using KYC.Application.UseCases.Customers.IntegrationEvents;
using KYC.Application.UseCases.Customers.Projections;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.SeedWork;
using KYC.Domain.ValueObjects;

namespace KYC.Infrastructure.UnitTests.Analytics;

/// <summary>A clock tests can move forward, so a customer's events happen at known instants.</summary>
internal sealed class SettableClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}

internal static class AnalyticsTestData
{
    /// <summary>Changes the customer's details (an update with identical details raises no event).</summary>
    public static void Rename(Customer customer, string firstName, TimeProvider clock) =>
        customer.UpdateDetails(PersonName.Create(firstName, "Lovelace"), customer.DateOfBirth, customer.Address, clock);

    public static readonly DateTimeOffset RegisteredAt = new(2026, 3, 10, 9, 30, 0, TimeSpan.Zero);

    /// <summary>
    /// What the worker hands the projections for <paramref name="domainEvent"/>: its integration event and the
    /// customer's current state.
    /// </summary>
    public static CustomerProjectionContext Context(Customer customer, IDomainEvent domainEvent) => new(
        (CustomerIntegrationEvent)(new CustomerIntegrationEventMapper().Map(domainEvent)?.Event
            ?? throw new InvalidOperationException("Not published.")),
        CustomerSnapshot.From(customer));

    /// <summary>A customer born 1990-05-17 (35 at <see cref="RegisteredAt"/>), with a UK address.</summary>
    public static Customer Register(SettableClock clock, string? country = "United Kingdom") =>
        Customer.Register(
            PersonName.Create("Ada", "Lovelace"),
            DateOfBirth.Create(new DateOnly(1990, 5, 17), clock),
            new Address("12 St James's Square", "London", "England", country, "SW1Y 4JH"),
            clock);
}
