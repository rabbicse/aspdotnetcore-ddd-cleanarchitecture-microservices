using Payout.Application.IntegrationEvents;
using Payout.Domain.Payouts;

namespace Payout.Infrastructure.UnitTests;

public class PayoutIntegrationEventMapperTests
{
    private static readonly DateTime Now = new(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc);
    private readonly PayoutIntegrationEventMapper _mapper = new();

    [Fact]
    public void A_success_goes_to_payout_results_keyed_by_withdrawal()
    {
        var payoutId = Guid.NewGuid();
        var withdrawalId = Guid.NewGuid();

        var outgoing = _mapper.Map(new PayoutSucceededDomainEvent(payoutId, withdrawalId, 2, "FB-1", Now));

        Assert.NotNull(outgoing);
        Assert.Equal(("payout.results", withdrawalId.ToString()), (outgoing.Topic, outgoing.Key));
        var succeeded = Assert.IsType<PayoutSucceededIntegrationEvent>(outgoing.Event);
        Assert.Equal((payoutId, withdrawalId, 2, "FB-1"),
            (succeeded.PayoutId, succeeded.WithdrawalId, succeeded.Attempts, succeeded.BankReference));
    }

    [Fact]
    public void A_failure_goes_to_payout_results_with_its_reason()
    {
        var withdrawalId = Guid.NewGuid();

        var outgoing = _mapper.Map(new PayoutFailedDomainEvent(Guid.NewGuid(), withdrawalId, 5, "attempts-exhausted", Now));

        Assert.NotNull(outgoing);
        Assert.Equal(withdrawalId.ToString(), outgoing.Key);
        var failed = Assert.IsType<PayoutFailedIntegrationEvent>(outgoing.Event);
        Assert.Equal(("attempts-exhausted", 5), (failed.ReasonCode, failed.Attempts));
    }

    [Fact]
    public void An_outcome_has_a_stable_event_id_and_the_domain_events_time()
    {
        var payoutId = Guid.NewGuid();
        var withdrawalId = Guid.NewGuid();

        var first = _mapper.Map(new PayoutSucceededDomainEvent(payoutId, withdrawalId, 1, "FB-1", Now))!.Event;
        var rerun = _mapper.Map(new PayoutSucceededDomainEvent(payoutId, withdrawalId, 2, "FB-1", Now.AddMinutes(1)))!.Event;
        var failed = _mapper.Map(new PayoutFailedDomainEvent(payoutId, withdrawalId, 1, "bank-declined", Now))!.Event;
        var other = _mapper.Map(new PayoutSucceededDomainEvent(Guid.NewGuid(), withdrawalId, 1, "FB-1", Now))!.Event;

        // A re-run of the same outcome (after a crash before the commit) carries the same id, so inboxes drop it.
        Assert.Equal(first.EventId, rerun.EventId);
        Assert.Equal(StableEventId.For("payout.succeeded.v1", payoutId), first.EventId);
        Assert.NotEqual(first.EventId, failed.EventId);
        Assert.NotEqual(first.EventId, other.EventId);
        Assert.Equal(8, first.EventId.Version);
        Assert.Equal(Now, first.OccurredOnUtc);
    }

    [Fact]
    public void Requests_and_retries_stay_internal()
    {
        Assert.Null(_mapper.Map(new PayoutRequestedDomainEvent(Guid.NewGuid(), Guid.NewGuid(), Now)));
        Assert.Null(_mapper.Map(new PayoutAttemptFailedDomainEvent(Guid.NewGuid(), Guid.NewGuid(), 1, "timeout", Now, Now)));
    }

    [Fact]
    public void An_attempt_asks_the_bank_on_partners_bank_payment_requests_keyed_by_the_payout_id()
    {
        var payoutId = Guid.NewGuid();

        var first = _mapper.Map(new PayoutBankPaymentRequestedDomainEvent(payoutId, Guid.NewGuid(), 1, 25_000, "BDT", "OK-1", Now));
        var second = _mapper.Map(new PayoutBankPaymentRequestedDomainEvent(payoutId, Guid.NewGuid(), 2, 25_000, "BDT", "OK-1", Now));

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(("partners.bank-payment-requests", payoutId.ToString()), (first.Topic, first.Key));
        Assert.Equal(first.Key, second.Key); // the same key, the bank's idempotency key, on every attempt
        var request = Assert.IsType<BankPaymentRequestedIntegrationEvent>(first.Event);
        Assert.Equal((payoutId, 1, 25_000L, "BDT", "OK-1"),
            (request.PayoutId, request.Attempt, request.Amount, request.Currency, request.BeneficiaryRef));
        Assert.Equal(StableEventId.For("payout.bank-payment-requested.v1", $"{payoutId:D}:1"), first.Event.EventId);
        Assert.NotEqual(first.Event.EventId, second.Event.EventId); // one event per attempt
        Assert.Equal(Now, first.Event.OccurredOnUtc);
    }
}
