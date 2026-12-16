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
    public void Requests_and_retries_stay_internal()
    {
        Assert.Null(_mapper.Map(new PayoutRequestedDomainEvent(Guid.NewGuid(), Guid.NewGuid(), Now)));
        Assert.Null(_mapper.Map(new PayoutAttemptFailedDomainEvent(Guid.NewGuid(), Guid.NewGuid(), 1, "timeout", Now, Now)));
    }
}
