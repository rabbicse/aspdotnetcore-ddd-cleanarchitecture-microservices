using KYC.Domain.SeedWork;
using KYC.Domain.ValueObjects;

namespace KYC.Domain.UnitTests;

public class DateOfBirthTests
{
    // "Today" for every test: 28 October 2026 (UTC).
    private static readonly TimeProvider Clock = new FixedTimeProvider(new DateTimeOffset(2026, 10, 28, 12, 0, 0, TimeSpan.Zero));
    private static readonly DateOnly Today = new(2026, 10, 28);

    [Fact]
    public void A_date_in_the_past_is_accepted()
    {
        var dob = DateOfBirth.Create(new DateOnly(1990, 5, 17), Clock);

        Assert.Equal(new DateOnly(1990, 5, 17), dob.Value);
        Assert.Equal("1990-05-17", dob.ToString());
    }

    [Fact]
    public void Today_is_accepted()
    {
        Assert.Equal(Today, DateOfBirth.Create(Today, Clock).Value);
    }

    [Fact]
    public void Tomorrow_is_rejected()
    {
        var error = Assert.Throws<DomainException>(() => DateOfBirth.Create(Today.AddDays(1), Clock));

        Assert.Contains("future", error.Message);
    }

    [Fact]
    public void The_minimum_date_is_accepted_and_the_day_before_is_rejected()
    {
        Assert.Equal(DateOfBirth.Minimum, DateOfBirth.Create(DateOfBirth.Minimum, Clock).Value);
        Assert.Throws<DomainException>(() => DateOfBirth.Create(DateOfBirth.Minimum.AddDays(-1), Clock));
    }

    [Fact]
    public void The_clock_decides_what_the_future_is()
    {
        var dob = new DateOnly(2020, 1, 1);
        var before = new FixedTimeProvider(new DateTimeOffset(2019, 12, 31, 23, 0, 0, TimeSpan.Zero));
        var on = new FixedTimeProvider(new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));

        Assert.Throws<DomainException>(() => DateOfBirth.Create(dob, before));
        Assert.Equal(dob, DateOfBirth.Create(dob, on).Value);
    }

    [Fact]
    public void A_clock_is_required()
    {
        Assert.Throws<ArgumentNullException>(() => DateOfBirth.Create(Today, null!));
    }

    [Theory]
    [InlineData("1990-05-17", "2026-05-16", 35)]
    [InlineData("1990-05-17", "2026-05-17", 36)]
    [InlineData("1990-05-17", "2026-10-28", 36)]
    // A leap-day birthday is celebrated on 28 February in non-leap years.
    [InlineData("2000-02-29", "2001-02-27", 0)]
    [InlineData("2000-02-29", "2001-02-28", 1)]
    public void Age_is_counted_in_whole_years(string dob, string on, int expected)
    {
        var date = DateOfBirth.Create(DateOnly.Parse(dob), Clock);

        Assert.Equal(expected, date.AgeOn(DateOnly.Parse(on)));
    }

    [Fact]
    public void Dates_of_birth_with_the_same_date_are_equal()
    {
        Assert.Equal(DateOfBirth.Create(Today, Clock), DateOfBirth.Create(Today, Clock));
        Assert.NotEqual(DateOfBirth.Create(Today, Clock), DateOfBirth.Create(Today.AddDays(-1), Clock));
    }
}
