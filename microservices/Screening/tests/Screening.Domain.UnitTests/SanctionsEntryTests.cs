using Screening.Domain.Sanctions;
using Screening.Domain.SeedWork;

namespace Screening.Domain.UnitTests;

public class SanctionsEntryTests
{
    private static readonly DateTime Now = new(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc);

    private static SanctionsEntry Entry(string fullName = "Anna Watchlist", params string[] aliases) =>
        SanctionsEntry.Create(Guid.CreateVersion7(), fullName, aliases, "DEMO", "DEMO-FICTIONAL", Now);

    [Fact]
    public void A_new_entry_is_active_at_version_1_with_its_name_normalised()
    {
        var entry = Entry("  Ánna  Watch-List ", "Anna W. List");

        Assert.True(entry.IsActive);
        Assert.Equal(1, entry.Version);
        Assert.Equal("Ánna  Watch-List", entry.FullName);
        Assert.Equal("anna watch list", entry.NormalisedName);
        Assert.Equal(["Anna W. List"], entry.Aliases);
        Assert.Equal(Now, entry.AddedOnUtc);
        Assert.Equal(Now, entry.UpdatedOnUtc);
    }

    [Theory]
    [InlineData("Anna")]
    [InlineData("  ")]
    [InlineData("!!! ???")]
    public void A_name_needs_two_words(string fullName)
    {
        Assert.Throws<DomainException>(() => Entry(fullName));
    }

    [Theory]
    [InlineData("Anna Watchlist", true)]
    [InlineData("  Ánna  Watch-List ", true)]
    [InlineData("Anna", false)]
    [InlineData("  ", false)]
    [InlineData("!!! ???", false)]
    [InlineData(null, false)]
    public void IsListedName_is_the_rule_Create_enforces(string? name, bool listed)
    {
        Assert.Equal(listed, SanctionsEntry.IsListedName(name));

        if (listed)
        {
            Assert.NotNull(Entry(name!));
        }
        else
        {
            Assert.Throws<DomainException>(() => Entry(name!));
        }
    }

    [Fact]
    public void A_name_over_the_length_limit_is_not_a_listed_name()
    {
        var longest = "Anna " + new string('x', SanctionsEntry.MaxNameLength - 5);
        var tooLong = longest + "x";

        Assert.True(SanctionsEntry.IsListedName(longest));
        Assert.False(SanctionsEntry.IsListedName(tooLong));
        Assert.Throws<DomainException>(() => Entry(tooLong));
    }

    [Fact]
    public void An_alias_needs_two_words_too_and_repeats_are_dropped()
    {
        Assert.Throws<DomainException>(() => Entry("Anna Watchlist", "Anna"));

        var entry = Entry("Anna Watchlist", "ANNA watchlist", "Anne Watchlist", "anne  WATCHLIST");
        Assert.Equal(["Anne Watchlist"], entry.Aliases);
    }

    [Fact]
    public void A_list_source_is_required()
    {
        Assert.Throws<DomainException>(() => SanctionsEntry.Create(Guid.NewGuid(), "Anna Watchlist", null, " ", null, Now));
        Assert.Throws<DomainException>(() => SanctionsEntry.Create(Guid.Empty, "Anna Watchlist", null, "DEMO", null, Now));
    }

    [Fact]
    public void Updating_bumps_the_version_but_the_same_values_change_nothing()
    {
        var entry = Entry();

        Assert.False(entry.Update("Anna Watchlist", [], "DEMO", "DEMO-FICTIONAL", Now.AddMinutes(1)));
        Assert.Equal(1, entry.Version);

        Assert.True(entry.Update("Anna Watchlist", ["Ann Watchlist"], "DEMO", "DEMO-FICTIONAL", Now.AddMinutes(2)));
        Assert.Equal(2, entry.Version);
        Assert.Equal(Now.AddMinutes(2), entry.UpdatedOnUtc);
    }

    [Fact]
    public void Removing_is_a_soft_delete_and_repeating_it_changes_nothing()
    {
        var entry = Entry();

        Assert.True(entry.Remove(Now.AddMinutes(1)));
        Assert.False(entry.IsActive);
        Assert.Equal(2, entry.Version);
        Assert.Equal(Now.AddMinutes(1), entry.RemovedOnUtc);

        Assert.False(entry.Remove(Now.AddMinutes(2)));
        Assert.Equal(2, entry.Version);
        Assert.Throws<DomainException>(() => entry.Update("Anna Other", [], "DEMO", null, Now.AddMinutes(3)));
    }

    [Fact]
    public void A_candidate_carries_the_id_and_the_names()
    {
        var entry = Entry("Anna Watchlist", "Ann Watchlist");

        var candidate = entry.ToCandidate();

        Assert.Equal(entry.Id, candidate.EntryId);
        Assert.Equal(["Ann Watchlist"], candidate.Aliases);
        Assert.DoesNotContain("Anna", candidate.ToString(), StringComparison.Ordinal);
    }
}
