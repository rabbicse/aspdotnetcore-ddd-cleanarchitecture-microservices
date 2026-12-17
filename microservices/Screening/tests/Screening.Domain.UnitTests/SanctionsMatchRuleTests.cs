using Screening.Domain.Sanctions;
using Screening.Domain.ScreeningChecks;

namespace Screening.Domain.UnitTests;

/// <summary>
/// The matching rule's thresholds, as documented in the Screening README: every listed word found, one typo allowed
/// in a listed word of 6+ letters, score at least 0.9. Every demo case of the old exact-token list still behaves the
/// same; typos are the deliberate change.
/// </summary>
public class SanctionsMatchRuleTests
{
    private static SanctionsMatch? Match(string fullName) =>
        SanctionsMatchRule.BestMatch(ScreenedName.Parse(fullName), DemoSanctions.Candidates);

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
    public void Every_demo_name_still_matches_exactly(string fullName)
    {
        var match = Match(fullName);

        Assert.NotNull(match);
        Assert.Equal(1.0, match.Score);
    }

    [Theory]
    [InlineData("Rahim Uddin")]
    [InlineData("Ivan Sanction")]     // two letters short of "sanctioned"
    [InlineData("Ivan")]
    [InlineData("Sanctioned")]
    [InlineData("Ivana Sanctioned")]  // "ivan" has 4 letters: exact only
    [InlineData("Olga Embargoed")]    // two edits
    [InlineData("Doris Blacklist")]   // "boris" has 5 letters: exact only
    [InlineData("Ivn Sanctioned")]
    [InlineData("Malory Watchlst")]   // two typos in a two-word name: 0.87 < 0.9
    [InlineData("Victor Frozen")]     // "assets" missing
    public void Near_misses_do_not_match(string fullName)
    {
        Assert.Null(Match(fullName));
    }

    [Theory]
    [InlineData("Ivan Sanctionned", 0.95)]     // insertion
    [InlineData("Ivan Sanctoined", 0.95)]      // swapped neighbours count as one edit
    [InlineData("Ivan Sanktioned", 0.95)]      // substitution
    [InlineData("Olga Embarg", 0.9286)]        // deletion in a 7-letter word
    [InlineData("Malory Watchlist", 0.9286)]
    [InlineData("Victor Frozen Asets", 0.9444)]
    public void One_typo_in_a_long_word_matches_with_a_lower_score(string fullName, double score)
    {
        var match = Match(fullName);

        Assert.NotNull(match);
        Assert.Equal(score, Math.Round(match.Score, 4));
    }

    [Fact]
    public void An_alias_matches_like_the_full_name()
    {
        var match = Match("Viktor Frozenassets");

        Assert.NotNull(match);
        Assert.Equal(DemoSanctions.VictorFrozenAssets, match.EntryId);
    }

    [Fact]
    public void The_matched_entry_is_named()
    {
        Assert.Equal(DemoSanctions.OlgaEmbargo, Match("Olga Embargo")!.EntryId);
    }

    [Fact]
    public void The_best_score_wins_then_the_lowest_id()
    {
        var exact = new SanctionsCandidate(Guid.Parse("00000000-0000-0000-0000-00000000000b"), "Anna Watchlist", []);
        var typo = new SanctionsCandidate(Guid.Parse("00000000-0000-0000-0000-00000000000a"), "Anna Watchlists", []);
        var twin = new SanctionsCandidate(Guid.Parse("00000000-0000-0000-0000-00000000000c"), "Anna Watchlist", []);

        var match = SanctionsMatchRule.BestMatch(ScreenedName.Parse("Anna Watchlist"), [twin, typo, exact]);

        Assert.Equal(exact.EntryId, match!.EntryId);
        Assert.Equal(1.0, match.Score);
    }

    [Fact]
    public void Each_word_of_the_name_is_used_once()
    {
        var candidate = new SanctionsCandidate(Guid.NewGuid(), "Anna Anna", []);

        Assert.Null(SanctionsMatchRule.BestMatch(ScreenedName.Parse("Anna Smith"), [candidate]));
        Assert.NotNull(SanctionsMatchRule.BestMatch(ScreenedName.Parse("Anna Anna"), [candidate]));
    }

    [Theory]
    [InlineData("sanctioned", "sanctioned", 0)]
    [InlineData("sanctioned", "sanctionned", 1)]
    [InlineData("sanctioned", "sanctoined", 1)]
    [InlineData("sanctioned", "sanction", 2)]
    [InlineData("abc", "abcdef", 2)] // capped at max + 1
    public void Distance_is_optimal_string_alignment(string a, string b, int expected)
    {
        Assert.Equal(expected, SanctionsMatchRule.Distance(a, b, max: 1));
    }

    [Fact]
    public void No_candidates_no_match()
    {
        Assert.Null(SanctionsMatchRule.BestMatch(ScreenedName.Parse("Ivan Sanctioned"), []));
    }
}
