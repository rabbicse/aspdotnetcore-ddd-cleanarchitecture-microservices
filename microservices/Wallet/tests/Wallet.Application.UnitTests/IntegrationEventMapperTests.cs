using Wallet.Application.IntegrationEvents;
using Wallet.Domain.TopUps;
using Wallet.Domain.Transfers;
using Wallet.Domain.Wallets;
using Wallet.Domain.Withdrawals;

namespace Wallet.Application.UnitTests;

/// <summary>The topics, keys and payloads of docs/events.md.</summary>
public class IntegrationEventMapperTests
{
    private static readonly DateTime Now = FixedTimeProvider.Default.UtcDateTime;
    private readonly WalletIntegrationEventMapper _mapper = new();

    [Fact]
    public void Wallet_opened_goes_to_wallet_events_keyed_by_wallet()
    {
        var walletId = Guid.NewGuid();
        var customerId = Guid.NewGuid();

        var outgoing = _mapper.Map(new WalletOpenedDomainEvent(walletId, customerId, "BDT", Now));

        Assert.NotNull(outgoing);
        Assert.Equal("wallet.events", outgoing.Topic);
        Assert.Equal(walletId.ToString(), outgoing.Key);
        Assert.Equal(new WalletOpenedIntegrationEvent(walletId, customerId, "BDT") { EventId = outgoing.Event.EventId, OccurredOnUtc = Now }, outgoing.Event);
    }

    [Fact]
    public void Topped_up_carries_the_balance_after_the_credit()
    {
        var e = new WalletToppedUpDomainEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 500, "BDT", 1_500, Now);

        var outgoing = _mapper.Map(e)!;

        var toppedUp = Assert.IsType<WalletToppedUpIntegrationEvent>(outgoing.Event);
        Assert.Equal(1_500, toppedUp.Balance);
        Assert.Equal(e.TopUpId, toppedUp.TopUpId);
        Assert.Equal(Now, toppedUp.OccurredOnUtc);
    }

    [Fact]
    public void A_top_up_request_goes_to_partners_card_charge_requests_keyed_by_top_up()
    {
        var e = new TopUpRequestedDomainEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 5_000, "BDT", Now);

        var outgoing = _mapper.Map(e)!;

        Assert.Equal("partners.card-charge-requests", outgoing.Topic);
        Assert.Equal(e.TopUpId.ToString(), outgoing.Key);
        Assert.Equal(
            new CardChargeRequestedIntegrationEvent(e.TopUpId, e.WalletId, 5_000, "BDT") { EventId = outgoing.Event.EventId, OccurredOnUtc = Now },
            outgoing.Event);
    }

    [Fact]
    public void A_declined_top_up_goes_to_wallet_events_keyed_by_wallet()
    {
        var e = new TopUpDeclinedDomainEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 5_000, "BDT", "card-declined", Now);

        var outgoing = _mapper.Map(e)!;

        Assert.Equal("wallet.events", outgoing.Topic);
        Assert.Equal(e.WalletId.ToString(), outgoing.Key);
        Assert.Equal(
            new TopUpDeclinedIntegrationEvent(e.WalletId, e.CustomerId, e.TopUpId, 5_000, "BDT", "card-declined")
            {
                EventId = outgoing.Event.EventId,
                OccurredOnUtc = Now,
            },
            outgoing.Event);
    }

    [Fact]
    public void A_transfer_request_goes_to_screening_requests_keyed_by_transfer()
    {
        var e = new TransferRequestedDomainEvent(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 2_500, "BDT", Now);

        var outgoing = _mapper.Map(e)!;

        Assert.Equal("screening.requests", outgoing.Topic);
        Assert.Equal(e.TransferId.ToString(), outgoing.Key);
        var requested = Assert.IsType<TransferScreeningRequestedIntegrationEvent>(outgoing.Event);
        Assert.Equal(e.RecipientCustomerId, requested.RecipientCustomerId);
        Assert.Equal(2_500, requested.Amount);
    }

    [Fact]
    public void Transfer_outcomes_go_to_wallet_events_keyed_by_the_senders_wallet()
    {
        var completed = new TransferCompletedDomainEvent(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 2_500, "BDT", Now);
        var rejected = new TransferRejectedDomainEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 2_500, "BDT", "recipient-flagged", Now);

        var a = _mapper.Map(completed)!;
        var b = _mapper.Map(rejected)!;

        Assert.Equal(("wallet.events", completed.SenderWalletId.ToString()), (a.Topic, a.Key));
        Assert.Equal(("wallet.events", rejected.SenderWalletId.ToString()), (b.Topic, b.Key));
        Assert.Equal("recipient-flagged", Assert.IsType<TransferRejectedIntegrationEvent>(b.Event).ReasonCode);
    }

    [Fact]
    public void A_withdrawal_request_goes_to_payout_requests_with_the_beneficiary_reference()
    {
        var e = new WithdrawalRequestedDomainEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 4_000, "BDT", "bank-ref-1", Now);

        var outgoing = _mapper.Map(e)!;

        Assert.Equal(("payout.requests", e.WithdrawalId.ToString()), (outgoing.Topic, outgoing.Key));
        var requested = Assert.IsType<PayoutRequestedIntegrationEvent>(outgoing.Event);
        Assert.Equal("bank-ref-1", requested.BeneficiaryRef);
        Assert.Equal(e.WalletId, requested.WalletId);
    }

    [Fact]
    public void Withdrawal_outcomes_go_to_wallet_events_keyed_by_wallet()
    {
        var completed = new WithdrawalCompletedDomainEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 4_000, "BDT", Now);
        var failed = new WithdrawalFailedDomainEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 4_000, "BDT", "bank-declined", Now);

        Assert.Equal(("wallet.events", completed.WalletId.ToString()), (_mapper.Map(completed)!.Topic, _mapper.Map(completed)!.Key));
        var outgoing = _mapper.Map(failed)!;
        Assert.Equal(("wallet.events", failed.WalletId.ToString()), (outgoing.Topic, outgoing.Key));
        Assert.Equal("bank-declined", Assert.IsType<WithdrawalFailedIntegrationEvent>(outgoing.Event).ReasonCode);
    }

    [Fact]
    public void No_event_wallet_publishes_carries_the_owner()
    {
        var carriers = typeof(WalletIntegrationEventMapper).Assembly.GetTypes()
            .Where(type => typeof(Mehedi.EventBus.IntegrationEvent).IsAssignableFrom(type) && !type.IsAbstract)
            .Where(type => type.Namespace == typeof(WalletIntegrationEventMapper).Namespace)
            .Where(type => type.GetProperty("OwnerId") is not null)
            .ToList();

        Assert.Empty(carriers);
    }

    [Fact]
    public void A_charge_asked_for_again_is_the_same_card_charge_request_under_a_new_event_id()
    {
        var topUpId = Guid.NewGuid();
        var walletId = Guid.NewGuid();
        var first = _mapper.Map(new TopUpRequestedDomainEvent(topUpId, walletId, Guid.NewGuid(), 5_000, "BDT", Now))!;

        var again = _mapper.Map(new TopUpChargeRequestedAgainDomainEvent(topUpId, walletId, Guid.NewGuid(), 5_000, "BDT", 1, Now))!;

        Assert.Equal(("partners.card-charge-requests", topUpId.ToString()), (again.Topic, again.Key));
        Assert.IsType<CardChargeRequestedIntegrationEvent>(first.Event);
        Assert.NotEqual(first.Event.EventId, again.Event.EventId);
        Assert.Equal(
            new CardChargeRequestedIntegrationEvent(topUpId, walletId, 5_000, "BDT") { EventId = again.Event.EventId, OccurredOnUtc = Now },
            again.Event);
    }

    [Fact]
    public void Lifecycle_and_received_events_stay_internal()
    {
        Assert.Null(_mapper.Map(new WalletSuspendedDomainEvent(Guid.NewGuid(), Guid.NewGuid(), "kyc-pending", Now)));
        Assert.Null(_mapper.Map(new WalletReactivatedDomainEvent(Guid.NewGuid(), Guid.NewGuid(), Now)));
        Assert.Null(_mapper.Map(new WalletClosedDomainEvent(Guid.NewGuid(), Guid.NewGuid(), 0, Now)));
        Assert.Null(_mapper.Map(new TransferReceivedDomainEvent(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, "BDT", 1, Now)));
    }

    [Fact]
    public void Hold_events_stay_internal()
    {
        Assert.Null(_mapper.Map(new HoldPlacedDomainEvent(Guid.NewGuid(), Guid.NewGuid(), 1, HoldReason.Transfer, Guid.NewGuid(), Now)));
        Assert.Null(_mapper.Map(new HoldCapturedDomainEvent(Guid.NewGuid(), Guid.NewGuid(), 1, Now)));
        Assert.Null(_mapper.Map(new HoldReleasedDomainEvent(Guid.NewGuid(), Guid.NewGuid(), 1, Now)));
    }
}
