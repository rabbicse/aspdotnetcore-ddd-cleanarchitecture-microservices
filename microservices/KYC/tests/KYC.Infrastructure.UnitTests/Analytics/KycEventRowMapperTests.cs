using KYC.Analytics.ClickHouse.Infrastructure.Feed;
using KYC.Application.UseCases.Customers.IntegrationEvents;
using KYC.Application.UseCases.Customers.Projections;
using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.Aggregates.CustomerAggregate.Events;
using KYC.Domain.SeedWork;

namespace KYC.Infrastructure.UnitTests.Analytics;

public class KycEventRowMapperTests
{
    private readonly SettableClock _clock = new(AnalyticsTestData.RegisteredAt);

    private static KycEventRow Map(Customer customer, IDomainEvent domainEvent) =>
        KycEventRowMapper.ToRow(AnalyticsTestData.Context(customer, domainEvent)) ?? throw new InvalidOperationException("No row.");

    [Fact]
    public void A_registration_becomes_a_created_row_with_country_and_age_band()
    {
        var customer = AnalyticsTestData.Register(_clock);
        var created = customer.DomainEvents.OfType<CustomerCreatedDomainEvent>().Single();

        var row = Map(customer, created);

        Assert.Equal(created.EventId, row.EventId);
        Assert.Equal(customer.Id, row.CustomerId);
        Assert.Equal("Created", row.EventType);
        Assert.Equal("Pending", row.Status);
        Assert.Equal("United Kingdom", row.Country);
        Assert.Equal("35-44", row.AgeBand);
        Assert.Equal(AnalyticsTestData.RegisteredAt.UtcDateTime, row.OccurredOn);
        Assert.Equal(DateTimeKind.Utc, row.OccurredOn.Kind);
    }

    [Fact]
    public void The_age_band_is_computed_on_the_day_of_the_event()
    {
        var customer = AnalyticsTestData.Register(_clock);
        _clock.Now = new DateTimeOffset(2035, 6, 1, 0, 0, 0, TimeSpan.Zero); // 45 by now
        AnalyticsTestData.Rename(customer, "Augusta", _clock);

        var row = Map(customer, customer.DomainEvents.OfType<CustomerUpdatedDomainEvent>().Single());

        Assert.Equal("Updated", row.EventType);
        Assert.Equal("45-54", row.AgeBand);
    }

    [Fact]
    public void A_customer_without_an_address_has_an_empty_country()
    {
        var customer = AnalyticsTestData.Register(_clock, country: null);

        Assert.Equal(string.Empty, Map(customer, customer.DomainEvents.Single()).Country);
    }

    [Fact]
    public void Verified_and_rejected_rows_carry_the_decision_and_the_customers_attributes()
    {
        var verified = AnalyticsTestData.Register(_clock);
        verified.Verify(_clock);
        var rejected = AnalyticsTestData.Register(_clock);
        rejected.Reject("Document expired", _clock);

        var verifiedRow = Map(verified, verified.DomainEvents.OfType<CustomerVerifiedDomainEvent>().Single());
        var rejectedRow = Map(rejected, rejected.DomainEvents.OfType<CustomerRejectedDomainEvent>().Single());

        Assert.Equal(("Verified", "Verified", "United Kingdom", "35-44"), (verifiedRow.EventType, verifiedRow.Status, verifiedRow.Country, verifiedRow.AgeBand));
        Assert.Equal(("Rejected", "Rejected", "United Kingdom", "35-44"), (rejectedRow.EventType, rejectedRow.Status, rejectedRow.Country, rejectedRow.AgeBand));
        Assert.Equal(verified.Id, verifiedRow.CustomerId);
    }

    [Fact]
    public void A_deletion_keeps_the_last_status()
    {
        var customer = AnalyticsTestData.Register(_clock);
        customer.Verify(_clock);
        customer.Delete(_clock);

        var row = Map(customer, customer.DomainEvents.OfType<CustomerDeletedDomainEvent>().Single());

        Assert.Equal(("Deleted", "Verified", "United Kingdom"), (row.EventType, row.Status, row.Country));
    }

    [Fact]
    public void No_personal_data_reaches_the_row()
    {
        var customer = AnalyticsTestData.Register(_clock);
        customer.Reject("Passport photo does not match", _clock);

        var values = customer.DomainEvents.Select(domainEvent => Map(customer, domainEvent))
            .SelectMany(row => new[] { row.EventType, row.Status, row.Country, row.AgeBand })
            .ToList();

        foreach (var personal in new[] { "Ada", "Lovelace", "1990", "London", "James", "SW1Y", "England", "Passport" })
        {
            Assert.DoesNotContain(values, value => value.Contains(personal, StringComparison.Ordinal));
        }

        // The row type itself has no place for them.
        Assert.Equal(
            ["EventId", "CustomerId", "EventType", "Status", "Country", "AgeBand", "OccurredOn"],
            typeof(KycEventRow).GetProperties().Select(property => property.Name).Where(name => name != "EqualityContract"));
    }

    [Fact]
    public void A_customer_gone_from_the_write_model_has_no_attributes()
    {
        var customer = AnalyticsTestData.Register(_clock);
        var context = AnalyticsTestData.Context(customer, customer.DomainEvents.Single()) with { Customer = null };

        var row = KycEventRowMapper.ToRow(context)!;

        Assert.Equal(("Created", "Pending", "", ""), (row.EventType, row.Status, row.Country, row.AgeBand));
    }

    [Fact]
    public void An_unknown_event_is_ignored()
    {
        Assert.Null(KycEventRowMapper.ToRow(new CustomerProjectionContext(new OtherEvent(Guid.NewGuid()), null)));
    }

    private sealed record OtherEvent(Guid CustomerId) : CustomerIntegrationEvent(CustomerId);
}
