using KYC.Domain.SeedWork;
using KYC.Domain.ValueObjects;

namespace KYC.Domain.UnitTests;

public class PersonNameTests
{
    [Fact]
    public void A_name_has_a_first_and_last_name()
    {
        var name = PersonName.Create("Ada", "Lovelace");

        Assert.Equal("Ada", name.FirstName);
        Assert.Equal("Lovelace", name.LastName);
        Assert.Equal("Ada Lovelace", name.FullName);
        Assert.Equal("Ada Lovelace", name.ToString());
    }

    [Fact]
    public void Parts_are_trimmed()
    {
        var name = PersonName.Create("  Ada ", " Lovelace  ");

        Assert.Equal("Ada", name.FirstName);
        Assert.Equal("Lovelace", name.LastName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_first_name_is_rejected(string? firstName)
    {
        var error = Assert.Throws<DomainException>(() => PersonName.Create(firstName, "Lovelace"));

        Assert.Contains("First name", error.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void A_blank_last_name_is_rejected(string? lastName)
    {
        var error = Assert.Throws<DomainException>(() => PersonName.Create("Ada", lastName));

        Assert.Contains("Last name", error.Message);
    }

    [Fact]
    public void A_part_of_exactly_the_maximum_length_is_accepted()
    {
        var part = new string('a', PersonName.MaxLength);

        var name = PersonName.Create(part, part);

        Assert.Equal(part, name.FirstName);
        Assert.Equal(part, name.LastName);
    }

    [Fact]
    public void A_part_longer_than_the_maximum_is_rejected()
    {
        var tooLong = new string('a', PersonName.MaxLength + 1);

        Assert.Throws<DomainException>(() => PersonName.Create(tooLong, "Lovelace"));
        Assert.Throws<DomainException>(() => PersonName.Create("Ada", tooLong));
    }

    [Fact]
    public void The_maximum_length_is_measured_after_trimming()
    {
        var padded = "  " + new string('a', PersonName.MaxLength) + "  ";

        Assert.Equal(PersonName.MaxLength, PersonName.Create(padded, "Lovelace").FirstName.Length);
    }

    [Fact]
    public void Names_with_the_same_parts_are_equal()
    {
        Assert.Equal(PersonName.Create("Ada", "Lovelace"), PersonName.Create(" Ada", "Lovelace "));
        Assert.NotEqual(PersonName.Create("Ada", "Lovelace"), PersonName.Create("Ada", "Byron"));
    }
}
