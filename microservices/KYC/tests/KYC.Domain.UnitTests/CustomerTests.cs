using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.Aggregates.CustomerAggregate.Events;
using KYC.Domain.SeedWork;
using KYC.Domain.ValueObjects;

namespace KYC.Domain.UnitTests;

public class CustomerTests
{
    // "Today" for every test: 28 October 2026.
    private static readonly DateTimeOffset Now = new(2026, 10, 28, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTime ValidDob = new(1990, 5, 17);

    private readonly TimeProvider _clock = new FixedTimeProvider(Now);

    private static Address SampleAddress() => new("12 St James's Square", "London", "England", "United Kingdom", "SW1Y 4JH");

    private Customer Register(
        string firstName = "Ada",
        string lastName = "Lovelace",
        DateTime? dob = null,
        Address? address = null) =>
        Customer.Register(firstName, lastName, dob ?? ValidDob, address ?? SampleAddress(), _clock);

    #region Registration
    [Fact]
    public void A_registered_customer_has_the_given_details_and_a_generated_id()
    {
        var address = SampleAddress();

        var customer = Customer.Register("Ada", "Lovelace", ValidDob, address, _clock);

        Assert.NotEqual(Guid.Empty, customer.Id);
        Assert.Equal("Ada", customer.FirstName);
        Assert.Equal("Lovelace", customer.LastName);
        Assert.Equal(ValidDob, customer.Dob);
        Assert.Equal(address, customer.Address);
    }

    [Fact]
    public void Every_customer_gets_its_own_id()
    {
        Assert.NotEqual(Register().Id, Register().Id);
    }

    [Fact]
    public void Names_are_trimmed()
    {
        var customer = Register(firstName: "  Ada ", lastName: " Lovelace  ");

        Assert.Equal("Ada", customer.FirstName);
        Assert.Equal("Lovelace", customer.LastName);
    }

    [Fact]
    public void A_customer_without_an_address_gets_the_empty_address()
    {
        var customer = Customer.Register("Ada", "Lovelace", ValidDob, address: null, _clock);

        Assert.NotNull(customer.Address);
        Assert.True(customer.Address.IsEmpty);
    }

    [Fact]
    public void Registration_requires_a_clock()
    {
        Assert.Throws<ArgumentNullException>(
            () => Customer.Register("Ada", "Lovelace", ValidDob, SampleAddress(), null!));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_first_name_is_rejected(string? firstName)
    {
        var error = Assert.ThrowsAny<ArgumentException>(() => Register(firstName: firstName!));

        Assert.Equal("firstName", error.ParamName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_last_name_is_rejected(string? lastName)
    {
        var error = Assert.ThrowsAny<ArgumentException>(() => Register(lastName: lastName!));

        Assert.Equal("lastName", error.ParamName);
    }

    [Fact]
    public void A_name_of_exactly_the_maximum_length_is_accepted()
    {
        var name = new string('a', Customer.MaxNameLength);

        var customer = Register(firstName: name, lastName: name);

        Assert.Equal(name, customer.FirstName);
        Assert.Equal(name, customer.LastName);
    }

    [Fact]
    public void A_name_longer_than_the_maximum_is_rejected()
    {
        var tooLong = new string('a', Customer.MaxNameLength + 1);

        Assert.Equal("firstName", Assert.Throws<ArgumentException>(() => Register(firstName: tooLong)).ParamName);
        Assert.Equal("lastName", Assert.Throws<ArgumentException>(() => Register(lastName: tooLong)).ParamName);
    }

    [Fact]
    public void The_maximum_name_length_is_measured_after_trimming()
    {
        var padded = "  " + new string('a', Customer.MaxNameLength) + "  ";

        var customer = Register(firstName: padded);

        Assert.Equal(Customer.MaxNameLength, customer.FirstName.Length);
    }

    [Fact]
    public void A_date_of_birth_in_the_future_is_rejected()
    {
        var tomorrow = Now.UtcDateTime.Date.AddDays(1);

        Assert.Throws<ArgumentOutOfRangeException>(() => Register(dob: tomorrow));
    }

    [Fact]
    public void A_date_of_birth_of_today_is_accepted_whatever_the_time_of_day()
    {
        var laterToday = Now.UtcDateTime.Date.AddHours(23);

        var customer = Register(dob: laterToday);

        Assert.Equal(laterToday, customer.Dob);
    }

    [Fact]
    public void A_date_of_birth_before_the_minimum_is_rejected()
    {
        var tooOld = Customer.MinimumDateOfBirth.AddDays(-1);

        Assert.Throws<ArgumentOutOfRangeException>(() => Register(dob: tooOld));
    }

    [Fact]
    public void The_minimum_date_of_birth_itself_is_accepted()
    {
        var customer = Register(dob: Customer.MinimumDateOfBirth);

        Assert.Equal(Customer.MinimumDateOfBirth, customer.Dob);
    }

    [Fact]
    public void The_clock_decides_what_the_future_is()
    {
        var dob = new DateTime(2020, 1, 1);
        var earlier = new FixedTimeProvider(new DateTimeOffset(2019, 12, 31, 0, 0, 0, TimeSpan.Zero));
        var later = new FixedTimeProvider(new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));

        Assert.Throws<ArgumentOutOfRangeException>(
            () => Customer.Register("Ada", "Lovelace", dob, null, earlier));
        Assert.Equal(dob, Customer.Register("Ada", "Lovelace", dob, null, later).Dob);
    }
    #endregion

    #region Registration event
    [Fact]
    public void Registering_raises_exactly_one_customer_created_event_carrying_the_customer_data()
    {
        var customer = Register();

        var domainEvent = Assert.IsType<CustomerCreatedDomainEvent>(Assert.Single(customer.DomainEvents));
        Assert.Equal(customer.Id, domainEvent.Id);
        Assert.Equal(customer.Id, domainEvent.AggregateId);
        Assert.Equal("Ada", domainEvent.FirstName);
        Assert.Equal("Lovelace", domainEvent.LastName);
        Assert.Equal(ValidDob, domainEvent.Dob);
        Assert.Equal(customer.Address, domainEvent.Address);
    }

    [Fact]
    public void The_event_is_stamped_with_the_time_of_the_clock()
    {
        var domainEvent = Assert.Single(Register().DomainEvents);

        Assert.Equal(Now.UtcDateTime, domainEvent.OccurredOn);
    }

    [Fact]
    public void The_event_type_name_is_the_event_store_event_type()
    {
        var domainEvent = Assert.Single(Register().DomainEvents);

        Assert.Equal("CustomerCreatedDomainEvent", domainEvent.MessageType);
    }
    #endregion

    #region Update
    [Fact]
    public void Update_changes_the_details_and_raises_a_customer_updated_event()
    {
        var customer = Register();
        customer.ClearDomainEvents();
        var newAddress = new Address("1 Main St", "Dhaka", "Dhaka Division", "Bangladesh", "1000");
        var newDob = new DateTime(1985, 12, 9);

        customer.Update("Grace", "Hopper", newDob, newAddress, _clock);

        Assert.Equal("Grace", customer.FirstName);
        Assert.Equal("Hopper", customer.LastName);
        Assert.Equal(newDob, customer.Dob);
        Assert.Equal(newAddress, customer.Address);

        var domainEvent = Assert.IsType<CustomerUpdatedDomainEvent>(Assert.Single(customer.DomainEvents));
        Assert.Equal(customer.Id, domainEvent.Id);
        Assert.Equal("Grace", domainEvent.FirstName);
        Assert.Equal("Hopper", domainEvent.LastName);
        Assert.Equal(newDob, domainEvent.Dob);
        Assert.Equal(newAddress, domainEvent.Address);
        Assert.Equal(Now.UtcDateTime, domainEvent.OccurredOn);
    }

    [Fact]
    public void Update_keeps_the_id()
    {
        var customer = Register();
        var id = customer.Id;

        customer.Update("Grace", "Hopper", ValidDob, SampleAddress(), _clock);

        Assert.Equal(id, customer.Id);
    }

    [Fact]
    public void Update_without_an_address_clears_the_address()
    {
        var customer = Register();

        customer.Update("Ada", "Lovelace", ValidDob, address: null, _clock);

        Assert.True(customer.Address.IsEmpty);
    }

    [Fact]
    public void Update_trims_names()
    {
        var customer = Register();

        customer.Update("  Grace ", " Hopper ", ValidDob, null, _clock);

        Assert.Equal("Grace", customer.FirstName);
        Assert.Equal("Hopper", customer.LastName);
    }

    [Fact]
    public void Updating_twice_records_both_changes_in_order()
    {
        var customer = Register();
        customer.ClearDomainEvents();

        customer.Update("Grace", "Hopper", ValidDob, null, _clock);
        customer.Update("Katherine", "Johnson", ValidDob, null, _clock);

        var events = customer.DomainEvents.Cast<CustomerUpdatedDomainEvent>().ToList();
        Assert.Equal(["Grace", "Katherine"], events.Select(e => e.FirstName));
    }

    [Theory]
    [InlineData("", "Hopper")]
    [InlineData("Grace", " ")]
    public void A_rejected_update_with_a_blank_name_changes_nothing_and_raises_no_event(string firstName, string lastName)
    {
        var customer = Register();
        customer.ClearDomainEvents();

        Assert.ThrowsAny<ArgumentException>(() => customer.Update(firstName, lastName, ValidDob, null, _clock));

        AssertUnchanged(customer);
    }

    [Fact]
    public void A_rejected_update_with_a_future_date_of_birth_changes_nothing_and_raises_no_event()
    {
        var customer = Register();
        customer.ClearDomainEvents();
        var future = Now.UtcDateTime.Date.AddDays(1);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => customer.Update("Grace", "Hopper", future, SampleAddress(), _clock));

        AssertUnchanged(customer);
    }

    [Fact]
    public void Update_requires_a_clock()
    {
        Assert.Throws<ArgumentNullException>(
            () => Register().Update("Grace", "Hopper", ValidDob, null, null!));
    }

    private static void AssertUnchanged(Customer customer)
    {
        Assert.Equal("Ada", customer.FirstName);
        Assert.Equal("Lovelace", customer.LastName);
        Assert.Equal(ValidDob, customer.Dob);
        Assert.Equal(SampleAddress(), customer.Address);
        Assert.Empty(customer.DomainEvents);
    }
    #endregion

    #region Delete
    [Fact]
    public void Delete_raises_a_customer_deleted_event_carrying_the_final_state()
    {
        var customer = Register();
        customer.ClearDomainEvents();

        customer.Delete(_clock);

        var domainEvent = Assert.IsType<CustomerDeletedDomainEvent>(Assert.Single(customer.DomainEvents));
        Assert.Equal(customer.Id, domainEvent.Id);
        Assert.Equal("Ada", domainEvent.FirstName);
        Assert.Equal("Lovelace", domainEvent.LastName);
        Assert.Equal(ValidDob, domainEvent.Dob);
        Assert.Equal(customer.Address, domainEvent.Address);
        Assert.Equal(Now.UtcDateTime, domainEvent.OccurredOn);
    }

    [Fact]
    public void Delete_requires_a_clock()
    {
        Assert.Throws<ArgumentNullException>(() => Register().Delete(null!));
    }
    #endregion

    #region Identity and events
    [Fact]
    public void Customers_are_equal_when_their_ids_are_equal()
    {
        var customer = Register();
        var sameCustomerLoadedAgain = Register();

        Assert.True(customer.Equals(customer));
        Assert.False(customer.Equals(sameCustomerLoadedAgain));
        Assert.True(customer != sameCustomerLoadedAgain);
    }

    [Fact]
    public void Clearing_the_events_removes_them_all()
    {
        var customer = Register();
        customer.Update("Grace", "Hopper", ValidDob, null, _clock);

        customer.ClearDomainEvents();

        Assert.Empty(customer.DomainEvents);
    }

    [Fact]
    public void The_exposed_events_cannot_be_used_to_change_the_aggregate()
    {
        var customer = Register();

        // A list handed out as read-only reports IsReadOnly; a raw List<T> would not.
        var exposed = Assert.IsAssignableFrom<IList<IDomainEvent>>(customer.DomainEvents);

        Assert.True(exposed.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => exposed.Clear());
    }
    #endregion
}
