using Screening.Domain.ScreeningChecks;

namespace Screening.Domain.UnitTests;

public class SanctionsListTests
{
    private static bool Matches(string fullName) => SanctionsList.Fictional.Matches(ScreenedName.Parse(fullName));

    [Theory]
    [InlineData("Ivan Sanctioned")]
    [InlineData("ivan SANCTIONED")]
    [InlineData("Sanctioned, Ivan")]
    [InlineData("Ivan Petrov Sanctioned")]
    [InlineData("Olga Embargo")]
    [InlineData("Boris Blacklist")]
    [InlineData("Mallory Watchlist")]
    [InlineData("Victor Frozen Assets")]
    [InlineData("victor frozen-assets")]
    [InlineData("Ívan Sánctioned")]
    public void Names_on_the_fictional_list_match(string fullName)
    {
        Assert.True(Matches(fullName));
    }

    [Theory]
    [InlineData("Rahim Uddin")]
    [InlineData("Ivan Sanction")]
    [InlineData("Ivan")]
    [InlineData("Sanctioned")]
    [InlineData("Ivana Sanctioned")]
    [InlineData("Olga Embargoed")]
    public void Other_names_do_not_match(string fullName)
    {
        Assert.False(Matches(fullName));
    }

    [Fact]
    public void The_fictional_list_is_seeded()
    {
        Assert.Equal(SanctionsList.FictionalEntries.Count, SanctionsList.Fictional.Count);
        Assert.Contains("Ivan Sanctioned", SanctionsList.FictionalEntries);
    }

    [Fact]
    public void A_list_can_be_built_from_any_entries()
    {
        var list = new SanctionsList(["Test Person", "test  PERSON"]);

        Assert.Equal(1, list.Count);
        Assert.True(list.Matches(ScreenedName.Parse("Person Test")));
    }
}
