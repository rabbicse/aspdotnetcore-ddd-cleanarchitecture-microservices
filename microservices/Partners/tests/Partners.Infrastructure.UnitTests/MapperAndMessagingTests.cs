using System.Reflection;
using System.Text.RegularExpressions;
using Mehedi.EventBus;
using Mehedi.EventBus.Kafka;
using Microsoft.Extensions.Configuration;
using Partners.Application.IntegrationEvents;
using Partners.Domain.BankPayments;
using Partners.Domain.CardCharges;
using Partners.Infrastructure.Messaging;

namespace Partners.Infrastructure.UnitTests;

public class MapperTests
{
    private static readonly DateTime Now = new(2026, 12, 18, 9, 0, 0, DateTimeKind.Utc);
    private readonly PartnersIntegrationEventMapper _mapper = new();

    [Fact]
    public void Stored_answers_get_stable_ids_keyed_by_the_partner_key()
    {
        var topUpId = Guid.NewGuid();
        var payoutId = Guid.NewGuid();

        var card = _mapper.Map(new CardChargeApprovedDomainEvent(topUpId, 10, "BDT", "ref", Now))!;
        var bank = _mapper.Map(new BankPaymentDeclinedDomainEvent(payoutId, 2, BankCodes.AccountClosed, stored: true, Now))!;

        Assert.Equal((PartnersTopics.CardChargeResults, topUpId.ToString(), StableEventId.For(Names.CardChargeApproved, topUpId), Now),
            (card.Topic, card.Key, card.Event.EventId, card.Event.OccurredOnUtc));
        Assert.Equal((PartnersTopics.BankPaymentResults, payoutId.ToString(), StableEventId.For(Names.BankPaymentDeclined, payoutId)),
            (bank.Topic, bank.Key, bank.Event.EventId));
    }

    [Fact]
    public void Unavailable_is_stable_per_attempt_and_unstored_refusals_are_not_stable()
    {
        var payoutId = Guid.NewGuid();

        var first = _mapper.Map(new BankPaymentUnavailableDomainEvent(payoutId, 1, BankCodes.Unavailable, Now))!;
        var second = _mapper.Map(new BankPaymentUnavailableDomainEvent(payoutId, 2, BankCodes.Unavailable, Now))!;
        var reusedA = _mapper.Map(new BankPaymentDeclinedDomainEvent(payoutId, 1, BankCodes.IdempotencyKeyReused, stored: false, Now))!;
        var reusedB = _mapper.Map(new BankPaymentDeclinedDomainEvent(payoutId, 1, BankCodes.IdempotencyKeyReused, stored: false, Now))!;

        Assert.NotEqual(first.Event.EventId, second.Event.EventId);
        Assert.Equal(first.Event.EventId, _mapper.Map(new BankPaymentUnavailableDomainEvent(payoutId, 1, BankCodes.Unavailable, Now))!.Event.EventId);
        Assert.NotEqual(reusedA.Event.EventId, reusedB.Event.EventId);
    }

    [Fact]
    public void Stable_ids_are_version_8_uuids()
    {
        var id = StableEventId.For(Names.BankPaymentAccepted, Guid.NewGuid());

        Assert.Equal(8, id.Version);
    }
}

public partial class MessagingTests
{
    [Fact]
    public void The_consumer_defaults_follow_the_event_contract()
    {
        var options = new KafkaConsumerOptions();

        ConsumerSettings.Apply(new ConfigurationBuilder().Build(), options);

        Assert.Equal("partners", options.GroupId);
        Assert.Equal(["partners.card-charge-requests", "partners.bank-payment-requests"], options.Topics);
        Assert.Equal("partners.dlq", options.DeadLetterTopic);
    }

    [Fact]
    public void Configuration_overrides_the_consumer_defaults()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Messaging:Consumer:GroupId"] = "partners-blue",
            ["Messaging:Consumer:Topics:0"] = PartnersTopics.BankPaymentRequests,
        }).Build();
        var options = new KafkaConsumerOptions();

        ConsumerSettings.Apply(configuration, options);

        Assert.Equal("partners-blue", options.GroupId);
        Assert.Equal([PartnersTopics.BankPaymentRequests], options.Topics);
        Assert.Equal("partners.dlq", options.DeadLetterTopic);
    }

    [Fact]
    public void Every_event_has_a_versioned_wire_name_and_Partners_publishes_only_partners_events()
    {
        var events = typeof(PartnersTopics).Assembly.GetTypes()
            .Where(type => typeof(IntegrationEvent).IsAssignableFrom(type) && !type.IsAbstract)
            .ToList();
        Assert.NotEmpty(events);

        foreach (var type in events)
        {
            var name = type.GetCustomAttribute<EventNameAttribute>()?.Name;
            Assert.NotNull(name);
            Assert.Matches(WireName(), name);
            var consumed = type.Namespace!.EndsWith(".Consumed", StringComparison.Ordinal);
            Assert.True(consumed || name.StartsWith("partners.", StringComparison.Ordinal), $"{type.Name} publishes {name}");
        }
    }

    [GeneratedRegex(@"^(wallet|payout|partners)\.[a-z]+(-[a-z]+)*\.v[0-9]+$")]
    private static partial Regex WireName();
}
