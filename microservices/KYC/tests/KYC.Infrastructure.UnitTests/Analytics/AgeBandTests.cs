using KYC.Analytics.ClickHouse.Infrastructure.Feed;

namespace KYC.Infrastructure.UnitTests.Analytics;

public class AgeBandTests
{
    [Theory]
    [InlineData("2010-06-01", "2026-06-01", "0-17")]
    [InlineData("2008-06-02", "2026-06-01", "0-17")] // turns 18 tomorrow
    [InlineData("2008-06-01", "2026-06-01", "18-24")] // 18th birthday today
    [InlineData("2001-06-02", "2026-06-01", "18-24")] // still 24
    [InlineData("2001-06-01", "2026-06-01", "25-34")]
    [InlineData("1990-05-17", "2026-03-10", "35-44")]
    [InlineData("1980-01-01", "2026-06-01", "45-54")]
    [InlineData("1970-01-01", "2026-06-01", "55-64")]
    [InlineData("1961-06-01", "2026-06-01", "65+")]
    [InlineData("1900-01-01", "2026-06-01", "65+")]
    public void The_band_follows_the_age_on_the_given_day(string dateOfBirth, string onDate, string expected)
    {
        Assert.Equal(expected, AgeBand.Of(DateOnly.Parse(dateOfBirth), DateOnly.Parse(onDate)));
    }

    [Theory]
    [InlineData("2026-02-27", 17)]
    [InlineData("2026-02-28", 18)]
    public void Someone_born_on_29_February_has_a_birthday_on_28_February_in_other_years(string onDate, int expected)
    {
        Assert.Equal(expected, AgeBand.AgeOn(new DateOnly(2008, 2, 29), DateOnly.Parse(onDate)));
    }

    [Fact]
    public void Every_band_is_listed()
    {
        Assert.Equal(["0-17", "18-24", "25-34", "35-44", "45-54", "55-64", "65+"], AgeBand.All);
    }
}
