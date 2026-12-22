using Mehedi.EventBus.Outbox;
using Microsoft.EntityFrameworkCore;
using Partners.Application.IntegrationEvents;
using Partners.Application.IntegrationEvents.Consumed;
using Partners.Application.UseCases.CardCharges;
using Partners.Domain.CardCharges;

namespace Partners.Infrastructure.UnitTests;

/// <summary>The fake card gateway end to end: handler, unit of work, outbox (with the re-arm), SQLite.</summary>
public class CardGatewayTests
{
    [Fact]
    public async Task A_charge_is_approved_stored_and_answered_under_a_stable_event_id()
    {
        await using var harness = new PartnersHarness();
        var topUpId = Guid.NewGuid();

        var result = await harness.SendAsync(new ChargeCardCommand(topUpId, Guid.NewGuid(), 120_000, "BDT"));

        Assert.Equal((CardChargeOutcome.Approved, false), (result.Outcome, result.Repeated));
        var charge = await harness.QueryAsync(db => db.CardCharges.AsNoTracking().SingleAsync(c => c.Id == topUpId));
        Assert.Equal((120_000L, CardCharge.ReferenceFor(topUpId), 1), (charge.Amount.MinorUnits, charge.Reference, charge.Requests));
        var message = Assert.Single(await harness.OutboxAsync());
        Assert.Equal((PartnersTopics.CardChargeResults, topUpId.ToString(), Names.CardChargeApproved),
            (message.Topic, message.Key, message.EventName));
        Assert.Equal(StableEventId.For(Names.CardChargeApproved, topUpId), message.Id);
        Assert.Contains(CardCharge.ReferenceFor(topUpId), message.Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_decline_rate_declines_new_charges_with_card_declined()
    {
        await using var harness = new PartnersHarness(cardDeclineRate: 0.5);
        harness.CardRandom.Sample = 0.1;
        var topUpId = Guid.NewGuid();

        var result = await harness.SendAsync(new ChargeCardCommand(topUpId, Guid.NewGuid(), 1_000, "BDT"));

        Assert.Equal((CardChargeOutcome.Declined, CardDeclineReasons.CardDeclined), (result.Outcome, result.ReasonCode));
        var message = Assert.Single(await harness.OutboxAsync());
        Assert.Equal((Names.CardChargeDeclined, StableEventId.For(Names.CardChargeDeclined, topUpId)), (message.EventName, message.Id));
    }

    [Fact]
    public async Task A_repeated_request_re_arms_the_published_answer_instead_of_charging_again()
    {
        await using var harness = new PartnersHarness();
        var topUpId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        await harness.SendAsync(new ChargeCardCommand(topUpId, walletId, 5_000, "BDT"));
        await harness.PublishAllAsync();

        var again = await harness.SendAsync(new ChargeCardCommand(topUpId, walletId, 5_000, "BDT"));

        Assert.True(again.Repeated);
        var message = Assert.Single(await harness.OutboxAsync());
        Assert.Null(message.PublishedOnUtc); // queued again for the relay
        Assert.Equal(0, message.Attempts);
        Assert.Equal(StableEventId.For(Names.CardChargeApproved, topUpId), message.Id);
        var charge = await harness.QueryAsync(db => db.CardCharges.AsNoTracking().SingleAsync(c => c.Id == topUpId));
        Assert.Equal(2, charge.Requests);
    }

    [Fact]
    public async Task A_repeated_request_whose_answer_is_still_pending_leaves_it_alone()
    {
        await using var harness = new PartnersHarness();
        var topUpId = Guid.NewGuid();
        await harness.SendAsync(new ChargeCardCommand(topUpId, Guid.NewGuid(), 5_000, "BDT"));

        await harness.SendAsync(new ChargeCardCommand(topUpId, Guid.NewGuid(), 5_000, "BDT"));

        Assert.Single(await harness.OutboxAsync());
    }

    [Fact]
    public async Task A_known_top_up_id_with_another_amount_is_refused_and_not_stored()
    {
        await using var harness = new PartnersHarness();
        var topUpId = Guid.NewGuid();
        await harness.SendAsync(new ChargeCardCommand(topUpId, Guid.NewGuid(), 5_000, "BDT"));

        var mismatch = await harness.SendAsync(new ChargeCardCommand(topUpId, Guid.NewGuid(), 6_000, "BDT"));

        Assert.Equal((CardChargeOutcome.Declined, CardDeclineReasons.IdempotencyKeyMismatch, true),
            (mismatch.Outcome, mismatch.ReasonCode, mismatch.Repeated));
        var messages = await harness.OutboxAsync();
        Assert.Equal(2, messages.Count);
        var declined = Assert.Single(messages, m => m.EventName == Names.CardChargeDeclined);
        Assert.NotEqual(StableEventId.For(Names.CardChargeDeclined, topUpId), declined.Id);
        var charge = await harness.QueryAsync(db => db.CardCharges.AsNoTracking().SingleAsync(c => c.Id == topUpId));
        Assert.Equal((CardChargeOutcome.Approved, 5_000L), (charge.Outcome, charge.Amount.MinorUnits)); // the first charge stands
    }

    [Fact]
    public async Task A_request_through_the_inbox_is_charged_once_even_when_redelivered()
    {
        await using var harness = new PartnersHarness();
        var requested = new CardChargeRequestedIntegrationEvent(Guid.NewGuid(), Guid.NewGuid(), 2_500, "BDT");

        await harness.DispatchAsync(PartnersTopics.CardChargeRequests, "wallet.card-charge-requested.v1", requested);
        await harness.DispatchAsync(PartnersTopics.CardChargeRequests, "wallet.card-charge-requested.v1", requested);

        var charge = await harness.QueryAsync(db => db.CardCharges.AsNoTracking().SingleAsync(c => c.Id == requested.TopUpId));
        Assert.Equal(1, charge.Requests); // the redelivery was dropped by the inbox
        Assert.Single(await harness.OutboxAsync());
        Assert.Equal(1, await harness.QueryAsync(db => db.Set<InboxMessage>().CountAsync(m => m.EventId == requested.EventId)));
    }
}
