using KYC.EventDriven.Infrastructure;
namespace KYC.Infrastructure.UnitTests.EventDriven;

public class IntegrationEventRegistryTests
{
    [Fact]
    public void Registered_event_is_found_by_name_and_by_type()
    {
        var registry = new IntegrationEventRegistry().Register<ThingHappened>();

        Assert.Equal("test.thing-happened.v1", registry.GetName(typeof(ThingHappened)));
        Assert.True(registry.TryGetType("test.thing-happened.v1", out var type));
        Assert.Equal(typeof(ThingHappened), type);
    }

    [Fact]
    public void Registering_the_same_type_twice_is_harmless()
    {
        var registry = new IntegrationEventRegistry().Register<ThingHappened>().Register<ThingHappened>();

        Assert.Single(registry.Names);
    }

    [Fact]
    public void Unknown_name_is_not_found()
    {
        var registry = new IntegrationEventRegistry().Register<ThingHappened>();

        Assert.False(registry.TryGetType("kyc.customer-created.v1", out _));
    }

    [Fact]
    public void An_event_without_a_name_is_rejected_because_the_wire_name_must_not_follow_the_CLR_name()
    {
        var error = Assert.Throws<InvalidOperationException>(() => new IntegrationEventRegistry().Register<UnnamedEvent>());

        Assert.Contains("wire name", error.Message);
    }

    [Theory]
    [InlineData("kyc.customer-created.v1", true)]
    [InlineData("ordering.order-placed.v12", true)]
    [InlineData("BadName", false)]
    [InlineData("kyc.customer-created", false)]
    [InlineData("kyc.Customer-created.v1", false)]
    [InlineData("kyc.customer-created.v0", false)]
    [InlineData("kyc..customer.v1", false)]
    [InlineData("", false)]
    public void Names_follow_service_event_version(string name, bool valid) =>
        Assert.Equal(valid, IntegrationEventRegistry.IsValidName(name));

    [Fact]
    public void A_badly_named_event_is_rejected_on_registration() =>
        Assert.Throws<InvalidOperationException>(() => new IntegrationEventRegistry().Register<BadlyNamedEvent>());

    [Fact]
    public void Two_events_cannot_share_a_name()
    {
        var registry = new IntegrationEventRegistry().Register<ThingHappened>();

        Assert.Throws<InvalidOperationException>(() => registry.Register<DuplicateNameEvent>());
    }

    [Fact]
    public void Asking_for_the_name_of_an_unregistered_event_explains_how_to_register_it()
    {
        var error = Assert.Throws<InvalidOperationException>(() => new IntegrationEventRegistry().GetName(typeof(ThingHappened)));

        Assert.Contains("Register", error.Message);
    }

    [Fact]
    public void Serialization_round_trips_and_uses_camelCase()
    {
        var original = new ThingHappened(Guid.NewGuid(), "x");

        var json = IntegrationEventSerializer.Serialize(original);
        var copy = IntegrationEventSerializer.Deserialize(typeof(ThingHappened), json);

        Assert.Contains("\"thingId\"", json);
        Assert.Equal(original, copy);
    }

    [Fact]
    public void The_partition_key_defaults_to_the_event_id_and_can_be_the_aggregate_id()
    {
        var thingId = Guid.NewGuid();

        Assert.Equal(thingId, new ThingHappened(thingId, "x").GetPartitionKey());
        var other = new OtherThing(1);
        Assert.Equal(other.EventId, other.GetPartitionKey());
    }
}
