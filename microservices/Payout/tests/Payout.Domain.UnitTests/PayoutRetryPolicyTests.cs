using Payout.Domain.Payouts;
using Payout.Domain.SeedWork;

namespace Payout.Domain.UnitTests;

public class PayoutRetryPolicyTests
{
    [Fact]
    public void The_delay_doubles_after_each_failed_attempt()
    {
        var policy = new PayoutRetryPolicy(10, TimeSpan.FromSeconds(2), TimeSpan.FromHours(1), jitter: 0);

        Assert.Equal(
            [2, 4, 8, 16, 32],
            Enumerable.Range(1, 5).Select(n => policy.DelayAfter(n, 0.3).TotalSeconds));
    }

    [Fact]
    public void The_delay_is_capped()
    {
        var policy = new PayoutRetryPolicy(50, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10), jitter: 0);

        Assert.Equal(TimeSpan.FromSeconds(10), policy.DelayAfter(4, 0));
        Assert.Equal(TimeSpan.FromSeconds(10), policy.DelayAfter(40, 0));
    }

    [Theory]
    [InlineData(0.0, 8.0)]
    [InlineData(0.5, 6.0)]
    [InlineData(0.999, 4.004)]
    public void Jitter_shortens_the_delay_by_up_to_its_share(double sample, double expectedSeconds)
    {
        var policy = new PayoutRetryPolicy(5, TimeSpan.FromSeconds(2), TimeSpan.FromMinutes(5), jitter: 0.5);

        Assert.Equal(expectedSeconds, policy.DelayAfter(3, sample).TotalSeconds, precision: 3);
    }

    [Fact]
    public void The_default_policy_makes_five_attempts()
    {
        Assert.Equal(5, PayoutRetryPolicy.Default.MaxAttempts);
        Assert.Equal(TimeSpan.FromSeconds(2), PayoutRetryPolicy.Default.BaseDelay);
    }

    [Fact]
    public void Nonsense_settings_are_refused()
    {
        Assert.Throws<DomainException>(() => new PayoutRetryPolicy(0, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)));
        Assert.Throws<DomainException>(() => new PayoutRetryPolicy(3, TimeSpan.Zero, TimeSpan.FromSeconds(1)));
        Assert.Throws<DomainException>(() => new PayoutRetryPolicy(3, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1)));
        Assert.Throws<DomainException>(() => new PayoutRetryPolicy(3, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), jitter: 1.5));
    }
}
