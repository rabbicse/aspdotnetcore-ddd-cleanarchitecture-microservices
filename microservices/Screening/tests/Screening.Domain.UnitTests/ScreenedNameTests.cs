using Screening.Domain.ScreeningChecks;
using Screening.Domain.SeedWork;

namespace Screening.Domain.UnitTests;

public class ScreenedNameTests
{
    [Theory]
    [InlineData("Ivan Sanctioned", "ivan sanctioned")]
    [InlineData("  IVAN    sanctioned  ", "ivan sanctioned")]
    [InlineData("José O'Brien-Smith", "jose o brien smith")]
    [InlineData("Zoë\tÅngström", "zoe angstrom")]
    [InlineData("Ivan,Sanctioned.", "ivan sanctioned")]
    [InlineData("Agent 47", "agent 47")]
    public void A_name_is_normalised(string fullName, string expected)
    {
        Assert.Equal(expected, ScreenedName.Parse(fullName).Value);
    }

    [Fact]
    public void First_and_last_name_make_one_full_name()
    {
        var name = ScreenedName.From("Ivan", "Sanctioned");

        Assert.Equal("ivan sanctioned", name.Value);
        Assert.Equal(["ivan", "sanctioned"], name.Tokens);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "")]
    [InlineData("  ", "--")]
    [InlineData("'", ".")]
    public void A_name_without_letters_or_digits_cannot_be_screened(string? firstName, string? lastName)
    {
        Assert.Throws<DomainException>(() => ScreenedName.From(firstName, lastName));
    }

    [Fact]
    public void A_name_longer_than_the_limit_is_refused()
    {
        Assert.Throws<DomainException>(() => ScreenedName.Parse(new string('a', ScreenedName.MaxLength + 1)));
    }

    [Fact]
    public void Names_that_normalise_alike_are_equal()
    {
        Assert.Equal(ScreenedName.Parse("Olga EMBARGO"), ScreenedName.Parse("olga   embargo"));
        Assert.NotEqual(ScreenedName.Parse("Olga Embargo"), ScreenedName.Parse("Embargo Olga"));
    }

    [Fact]
    public void ToString_never_returns_the_name()
    {
        var text = ScreenedName.Parse("Ivan Sanctioned").ToString();

        Assert.DoesNotContain("ivan", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("sanctioned", text, StringComparison.OrdinalIgnoreCase);
    }
}
