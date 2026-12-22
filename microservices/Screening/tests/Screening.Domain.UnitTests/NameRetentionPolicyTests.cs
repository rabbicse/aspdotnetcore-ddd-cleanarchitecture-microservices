using Screening.Domain.ScreeningChecks;
using Screening.Domain.SeedWork;

namespace Screening.Domain.UnitTests;

public class NameRetentionPolicyTests
{
    private static readonly DateTime Screened = new(2026, 11, 1, 9, 0, 0, DateTimeKind.Utc);

    private static ScreeningCheck Customer(string firstName, string lastName) =>
        ScreeningCheck.ScreenCustomer(
            Guid.CreateVersion7(), Guid.NewGuid(), ScreenedName.From(firstName, lastName), DemoSanctions.Candidates,
            Guid.NewGuid(), Screened, Screened);

    [Fact]
    public void The_default_keeps_a_name_for_30_days()
    {
        Assert.Equal(TimeSpan.FromDays(30), NameRetentionPolicy.Default.Retention);
        Assert.Equal(Screened, NameRetentionPolicy.Default.ErasableBefore(Screened.AddDays(30)));
    }

    [Fact]
    public void A_name_is_due_only_after_the_whole_retention()
    {
        var check = Customer("Ivan", "Sanctioned");
        var policy = NameRetentionPolicy.Default;

        Assert.False(policy.IsDue(check, Screened.AddDays(29)));
        Assert.False(policy.IsDue(check, Screened.AddDays(30))); // exactly 30 days: not yet
        Assert.True(policy.IsDue(check, Screened.AddDays(30).AddTicks(10)));
    }

    [Fact]
    public void An_erased_name_or_a_transfer_check_is_never_due()
    {
        var erased = Customer("Rahim", "Uddin");
        erased.ForgetName(Screened.AddDays(31));
        var transfer = ScreeningCheck.ScreenTransfer(
            Guid.CreateVersion7(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Money.Create(100, "BDT"), null, null, Guid.NewGuid(), Screened, Screened);

        Assert.False(NameRetentionPolicy.Default.IsDue(erased, Screened.AddDays(60)));
        Assert.False(NameRetentionPolicy.Default.IsDue(transfer, Screened.AddDays(60)));
    }

    [Fact]
    public void Erasing_a_due_name_keeps_everything_but_the_name()
    {
        var check = Customer("Ivan", "Sanctioned");
        var (status, reason, entry, score, requested, screened) =
            (check.Status, check.ReasonCode, check.MatchedSanctionsEntryId, check.MatchScore, check.RequestedOnUtc, check.ScreenedOnUtc);
        var now = Screened.AddDays(31);
        Assert.True(NameRetentionPolicy.Default.IsDue(check, now));

        check.ForgetName(now);

        Assert.Null(check.ScreenedName);
        Assert.Equal(now, check.NameErasedOnUtc);
        Assert.Equal((status, reason, entry, score, requested, screened),
            (check.Status, check.ReasonCode, check.MatchedSanctionsEntryId, check.MatchScore, check.RequestedOnUtc, check.ScreenedOnUtc));
        Assert.NotNull(check.MatchedSanctionsEntryId);
        Assert.False(NameRetentionPolicy.Default.IsDue(check, now));
    }

    [Fact]
    public void The_purge_erases_a_name_only_when_the_policy_says_it_is_due()
    {
        var check = Customer("Ivan", "Sanctioned");
        var policy = NameRetentionPolicy.Default;

        Assert.False(check.ForgetNameIfDue(policy, Screened.AddDays(30))); // not yet
        Assert.Equal("ivan sanctioned", check.ScreenedName);

        var now = Screened.AddDays(31);
        Assert.True(check.ForgetNameIfDue(policy, now));
        Assert.Null(check.ScreenedName);
        Assert.Equal(now, check.NameErasedOnUtc);

        Assert.False(check.ForgetNameIfDue(policy, now.AddDays(1))); // already erased: nothing changes
        Assert.Equal(now, check.NameErasedOnUtc);
    }

    [Fact]
    public void Local_and_unspecified_times_are_taken_as_UTC()
    {
        var unspecified = DateTime.SpecifyKind(Screened, DateTimeKind.Unspecified);

        Assert.Equal(DateTimeKind.Utc, NameRetentionPolicy.Default.ErasableBefore(unspecified).Kind);
        Assert.Equal(Screened.AddDays(-30), NameRetentionPolicy.Default.ErasableBefore(unspecified));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void The_retention_must_be_positive(int days)
    {
        Assert.Throws<DomainException>(() => new NameRetentionPolicy(TimeSpan.FromDays(days)));
    }
}
