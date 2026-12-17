using KYC.Domain.Aggregates.CustomerAggregate;
using KYC.Domain.Aggregates.CustomerAggregate.Events;
using KYC.Domain.Enums;
using KYC.Domain.SeedWork;
using KYC.Domain.ValueObjects;

namespace KYC.Domain.UnitTests;

public class CustomerTests
{
    // "Today" for every test: 28 October 2026.
    private static readonly DateTimeOffset Now = new(2026, 10, 28, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly ValidDob = new(1990, 5, 17);

    private readonly TimeProvider _clock = new FixedTimeProvider(Now);

    private static Address SampleAddress() => new("12 St James's Square", "London", "England", "United Kingdom", "SW1Y 4JH");

    private static PersonName Ada => PersonName.Create("Ada", "Lovelace");

    private DateOfBirth Dob(DateOnly? value = null) => DateOfBirth.Create(value ?? ValidDob, _clock);

    private Customer Register(Address? address = null) =>
        Customer.Register(Ada, Dob(), address ?? SampleAddress(), _clock);

    /// <summary>A registered customer whose registration event has already been dispatched.</summary>
    private Customer Registered()
    {
        var customer = Register();
        customer.ClearDomainEvents();
        return customer;
    }

    private Customer Verified()
    {
        var customer = Registered();
        customer.Verify(_clock);
        customer.ClearDomainEvents();
        return customer;
    }

    #region Registration
    [Fact]
    public void A_registered_customer_has_the_given_details_a_generated_id_and_is_pending()
    {
        var address = SampleAddress();

        var customer = Customer.Register(Ada, Dob(), address, _clock);

        Assert.NotEqual(Guid.Empty, customer.Id);
        Assert.Equal(Ada, customer.Name);
        Assert.Equal(Dob(), customer.DateOfBirth);
        Assert.Equal(address, customer.Address);
        Assert.Equal(KYCStatus.Pending, customer.Status);
        Assert.Null(customer.RejectionReason);
        Assert.False(customer.IsDeleted);
    }

    [Fact]
    public void Every_customer_gets_its_own_id()
    {
        Assert.NotEqual(Register().Id, Register().Id);
    }

    [Fact]
    public void A_customer_without_an_address_gets_the_empty_address()
    {
        var customer = Customer.Register(Ada, Dob(), address: null, _clock);

        Assert.NotNull(customer.Address);
        Assert.True(customer.Address.IsEmpty);
    }

    [Fact]
    public void Registration_requires_a_name_a_date_of_birth_and_a_clock()
    {
        Assert.Throws<ArgumentNullException>(() => Customer.Register(null!, Dob(), null, _clock));
        Assert.Throws<ArgumentNullException>(() => Customer.Register(Ada, null!, null, _clock));
        Assert.Throws<ArgumentNullException>(() => Customer.Register(Ada, Dob(), null, null!));
    }

    [Fact]
    public void Registering_raises_exactly_one_customer_created_event_carrying_the_customer_state()
    {
        var customer = Register();

        var domainEvent = Assert.IsType<CustomerCreatedDomainEvent>(Assert.Single(customer.DomainEvents));
        Assert.Equal(customer.Id, domainEvent.Id);
        Assert.Equal(customer.Id, domainEvent.AggregateId);
        Assert.Equal("Ada", domainEvent.FirstName);
        Assert.Equal("Lovelace", domainEvent.LastName);
        Assert.Equal(ValidDob, domainEvent.Dob);
        Assert.Equal(customer.Address, domainEvent.Address);
        Assert.Equal(KYCStatus.Pending, domainEvent.Status);
        Assert.Equal(Now.UtcDateTime, domainEvent.OccurredOn);
        Assert.Equal("CustomerCreatedDomainEvent", domainEvent.MessageType);
    }
    #endregion

    #region Update
    [Fact]
    public void Updating_changes_the_details_and_raises_a_customer_updated_event()
    {
        var customer = Registered();
        var name = PersonName.Create("Grace", "Hopper");
        var dob = Dob(new DateOnly(1985, 12, 9));
        var address = new Address("1 Main St", "Dhaka", "Dhaka Division", "Bangladesh", "1000");

        customer.UpdateDetails(name, dob, address, _clock);

        Assert.Equal(name, customer.Name);
        Assert.Equal(dob, customer.DateOfBirth);
        Assert.Equal(address, customer.Address);

        var domainEvent = Assert.IsType<CustomerUpdatedDomainEvent>(Assert.Single(customer.DomainEvents));
        Assert.Equal(customer.Id, domainEvent.Id);
        Assert.Equal("Grace", domainEvent.FirstName);
        Assert.Equal("Hopper", domainEvent.LastName);
        Assert.Equal(new DateOnly(1985, 12, 9), domainEvent.Dob);
        Assert.Equal(address, domainEvent.Address);
    }

    [Fact]
    public void Updating_keeps_the_id()
    {
        var customer = Registered();
        var id = customer.Id;

        customer.UpdateDetails(PersonName.Create("Grace", "Hopper"), Dob(), null, _clock);

        Assert.Equal(id, customer.Id);
    }

    [Fact]
    public void Updating_without_an_address_clears_the_address()
    {
        var customer = Registered();

        customer.UpdateDetails(Ada, Dob(), address: null, _clock);

        Assert.True(customer.Address.IsEmpty);
    }

    [Fact]
    public void Updating_to_the_current_details_changes_nothing_and_raises_no_event()
    {
        var customer = Registered();

        customer.UpdateDetails(PersonName.Create("Ada", "Lovelace"), Dob(), SampleAddress(), _clock);

        Assert.Empty(customer.DomainEvents);
    }

    [Fact]
    public void Updating_twice_records_both_changes_in_order()
    {
        var customer = Registered();

        customer.UpdateDetails(PersonName.Create("Grace", "Hopper"), Dob(), null, _clock);
        customer.UpdateDetails(PersonName.Create("Katherine", "Johnson"), Dob(), null, _clock);

        var events = customer.DomainEvents.Cast<CustomerUpdatedDomainEvent>().ToList();
        Assert.Equal(["Grace", "Katherine"], events.Select(e => e.FirstName));
    }

    [Fact]
    public void Update_requires_its_arguments()
    {
        var customer = Registered();

        Assert.Throws<ArgumentNullException>(() => customer.UpdateDetails(null!, Dob(), null, _clock));
        Assert.Throws<ArgumentNullException>(() => customer.UpdateDetails(Ada, null!, null, _clock));
        Assert.Throws<ArgumentNullException>(() => customer.UpdateDetails(Ada, Dob(), null, null!));
    }
    #endregion

    #region Verification
    [Fact]
    public void A_pending_customer_can_be_verified()
    {
        var customer = Registered();

        customer.Verify(_clock);

        Assert.Equal(KYCStatus.Verified, customer.Status);
        var domainEvent = Assert.IsType<CustomerVerifiedDomainEvent>(Assert.Single(customer.DomainEvents));
        Assert.Equal(customer.Id, domainEvent.Id);
        Assert.Equal(Now.UtcDateTime, domainEvent.OccurredOn);
    }

    [Fact]
    public void Verifying_a_verified_customer_again_changes_nothing_and_raises_no_event()
    {
        var customer = Verified();

        customer.Verify(_clock);

        Assert.Equal(KYCStatus.Verified, customer.Status);
        Assert.Empty(customer.DomainEvents);
    }

    [Fact]
    public void A_verified_customer_cannot_be_rejected()
    {
        var customer = Verified();

        var error = Assert.Throws<DomainException>(() => customer.Reject("No match", _clock));

        Assert.Contains("pending", error.Message);
        Assert.Equal(KYCStatus.Verified, customer.Status);
        Assert.Empty(customer.DomainEvents);
    }

    [Fact]
    public void Rejecting_a_rejected_customer_for_the_same_reason_changes_nothing_and_raises_no_event()
    {
        var customer = Registered();
        customer.Reject("No match", _clock);
        customer.ClearDomainEvents();

        customer.Reject("  No match ", _clock);

        Assert.Equal(KYCStatus.Rejected, customer.Status);
        Assert.Equal("No match", customer.RejectionReason);
        Assert.Empty(customer.DomainEvents);
    }

    [Fact]
    public void A_pending_customer_can_be_rejected_with_a_reason()
    {
        var customer = Registered();

        customer.Reject("  Documents do not match  ", _clock);

        Assert.Equal(KYCStatus.Rejected, customer.Status);
        Assert.Equal("Documents do not match", customer.RejectionReason);
        var domainEvent = Assert.IsType<CustomerRejectedDomainEvent>(Assert.Single(customer.DomainEvents));
        Assert.Equal("Documents do not match", domainEvent.Reason);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void A_rejection_needs_a_reason(string? reason)
    {
        var customer = Registered();

        Assert.Throws<DomainException>(() => customer.Reject(reason!, _clock));

        Assert.Equal(KYCStatus.Pending, customer.Status);
        Assert.Empty(customer.DomainEvents);
    }

    [Fact]
    public void A_rejection_reason_has_a_maximum_length()
    {
        var customer = Registered();

        customer.Reject(new string('a', Customer.MaxRejectionReasonLength), _clock);
        Assert.Throws<DomainException>(
            () => Registered().Reject(new string('a', Customer.MaxRejectionReasonLength + 1), _clock));
    }

    [Fact]
    public void A_rejected_customer_cannot_be_verified_or_rejected_for_another_reason()
    {
        var customer = Registered();
        customer.Reject("No match", _clock);
        customer.ClearDomainEvents();

        Assert.Throws<DomainException>(() => customer.Verify(_clock));
        Assert.Throws<DomainException>(() => customer.Reject("Again", _clock));

        Assert.Equal(KYCStatus.Rejected, customer.Status);
        Assert.Equal("No match", customer.RejectionReason);
        Assert.Empty(customer.DomainEvents);
    }

    [Fact]
    public void Changing_the_details_of_a_verified_customer_sends_it_back_to_pending()
    {
        var customer = Verified();

        customer.UpdateDetails(PersonName.Create("Grace", "Hopper"), Dob(), null, _clock);

        Assert.Equal(KYCStatus.Pending, customer.Status);
        var domainEvent = Assert.IsType<CustomerUpdatedDomainEvent>(Assert.Single(customer.DomainEvents));
        Assert.Equal(KYCStatus.Pending, domainEvent.Status);
    }

    [Fact]
    public void Changing_the_details_of_a_rejected_customer_clears_the_rejection_and_allows_a_new_review()
    {
        var customer = Registered();
        customer.Reject("Name does not match", _clock);

        customer.UpdateDetails(PersonName.Create("Grace", "Hopper"), Dob(), null, _clock);

        Assert.Equal(KYCStatus.Pending, customer.Status);
        Assert.Null(customer.RejectionReason);

        customer.Verify(_clock);
        Assert.Equal(KYCStatus.Verified, customer.Status);
    }

    [Fact]
    public void Verification_and_rejection_require_a_clock()
    {
        Assert.Throws<ArgumentNullException>(() => Registered().Verify(null!));
        Assert.Throws<ArgumentNullException>(() => Registered().Reject("No", null!));
    }
    #endregion

    #region Deletion
    [Fact]
    public void Deleting_marks_the_customer_deleted_and_raises_an_event_with_its_last_state()
    {
        var customer = Verified();

        customer.Delete(_clock);

        Assert.True(customer.IsDeleted);
        var domainEvent = Assert.IsType<CustomerDeletedDomainEvent>(Assert.Single(customer.DomainEvents));
        Assert.Equal(customer.Id, domainEvent.Id);
        Assert.Equal("Ada", domainEvent.FirstName);
        Assert.Equal(KYCStatus.Verified, domainEvent.Status);
        Assert.Equal(Now.UtcDateTime, domainEvent.OccurredOn);
    }

    [Fact]
    public void Deleting_a_deleted_customer_again_changes_nothing_and_raises_no_event()
    {
        var customer = Registered();
        customer.Delete(_clock);
        customer.ClearDomainEvents();

        customer.Delete(_clock);

        Assert.True(customer.IsDeleted);
        Assert.Empty(customer.DomainEvents);
    }

    [Fact]
    public void A_deleted_customer_accepts_no_further_changes()
    {
        var customer = Registered();
        customer.Delete(_clock);
        customer.ClearDomainEvents();

        Assert.Throws<DomainException>(() => customer.Verify(_clock));
        Assert.Throws<DomainException>(() => customer.Reject("No", _clock));
        Assert.Throws<DomainException>(() => customer.UpdateDetails(Ada, Dob(), null, _clock));

        Assert.Empty(customer.DomainEvents);
    }

    [Fact]
    public void Delete_requires_a_clock()
    {
        Assert.Throws<ArgumentNullException>(() => Registered().Delete(null!));
    }
    #endregion

    #region Identity and events
    [Fact]
    public void Customers_are_equal_only_when_they_have_the_same_id()
    {
        var customer = Register();

        Assert.True(customer.Equals(customer));
        Assert.False(customer.Equals(Register()));
        Assert.True(customer != Register());
    }

    [Fact]
    public void Clearing_the_events_removes_them_all()
    {
        var customer = Register();
        customer.Verify(_clock);

        customer.ClearDomainEvents();

        Assert.Empty(customer.DomainEvents);
    }

    [Fact]
    public void The_exposed_events_cannot_be_used_to_change_the_aggregate()
    {
        var exposed = Assert.IsAssignableFrom<IList<IDomainEvent>>(Register().DomainEvents);

        Assert.True(exposed.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => exposed.Clear());
    }

    [Fact]
    public void A_full_lifecycle_raises_one_event_per_change_in_order()
    {
        var customer = Register();

        customer.UpdateDetails(PersonName.Create("Grace", "Hopper"), Dob(), null, _clock);
        customer.Verify(_clock);
        customer.Delete(_clock);

        Assert.Equal(
            [typeof(CustomerCreatedDomainEvent), typeof(CustomerUpdatedDomainEvent),
             typeof(CustomerVerifiedDomainEvent), typeof(CustomerDeletedDomainEvent)],
            customer.DomainEvents.Select(e => e.GetType()));
    }
    #endregion

    #region Ownership and screening freshness
    [Fact]
    public void A_customer_registered_by_a_user_belongs_to_that_user()
    {
        var customer = Customer.Register(Ada, Dob(), null, _clock, ownerId: "user-1");

        Assert.Equal("user-1", customer.OwnerId);
        Assert.True(customer.IsOwnedBy("user-1"));
        Assert.False(customer.IsOwnedBy("user-2"));
        Assert.False(customer.IsOwnedBy(null));
    }

    [Fact]
    public void A_customer_registered_without_a_user_has_no_owner()
    {
        var customer = Register();

        Assert.Null(customer.OwnerId);
        Assert.False(customer.IsOwnedBy(null));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_owner_is_refused(string ownerId)
    {
        Assert.Throws<DomainException>(() => Customer.Register(Ada, Dob(), null, _clock, ownerId));
    }

    [Fact]
    public void An_owner_id_longer_than_the_limit_is_refused()
    {
        Assert.Throws<DomainException>(() =>
            Customer.Register(Ada, Dob(), null, _clock, new string('u', Customer.MaxOwnerIdLength + 1)));
        Assert.NotNull(Customer.Register(Ada, Dob(), null, _clock, new string('u', Customer.MaxOwnerIdLength)));
    }

    [Fact]
    public void The_owner_does_not_change_with_the_details()
    {
        var customer = Customer.Register(Ada, Dob(), null, _clock, ownerId: "user-1");

        customer.UpdateDetails(PersonName.Create("Ada", "Byron"), Dob(), null, _clock);

        Assert.Equal("user-1", customer.OwnerId);
    }

    [Fact]
    public void Registration_records_when_the_details_were_submitted()
    {
        Assert.Equal(Now.UtcDateTime, Register().DetailsChangedAt);
    }

    [Fact]
    public void A_change_of_details_moves_the_submission_time_and_an_identical_update_does_not()
    {
        var customer = Registered();
        var later = new FixedTimeProvider(Now.AddHours(1));

        customer.UpdateDetails(Ada, Dob(), SampleAddress(), later); // same details: nothing changes
        Assert.Equal(Now.UtcDateTime, customer.DetailsChangedAt);

        customer.UpdateDetails(PersonName.Create("Ada", "Byron"), Dob(), SampleAddress(), later);
        Assert.Equal(Now.AddHours(1).UtcDateTime, customer.DetailsChangedAt);
    }

    [Fact]
    public void A_check_made_before_the_details_changed_is_out_of_date()
    {
        var customer = Registered();
        customer.UpdateDetails(PersonName.Create("Ada", "Byron"), Dob(), null, new FixedTimeProvider(Now.AddHours(1)));

        Assert.True(customer.WasChangedAfter(Now.AddMinutes(30).UtcDateTime));
        Assert.False(customer.WasChangedAfter(Now.AddHours(1).UtcDateTime));
        Assert.False(customer.WasChangedAfter(Now.AddHours(2).UtcDateTime));
    }
    #endregion
}
