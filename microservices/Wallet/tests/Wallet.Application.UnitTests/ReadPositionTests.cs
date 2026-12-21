using Wallet.Application.Abstractions.ReadConsistency;

namespace Wallet.Application.UnitTests;

/// <summary>
/// The <c>X-Read-After</c> token: a PostgreSQL LSN (<c>XXXXXXXX/XXXXXXXX</c>, hex). Only that shape is accepted, because
/// the token ends up inside a <c>WAIT FOR LSN '...'</c> literal (WAIT takes no bind parameters).
/// </summary>
public sealed class ReadPositionTests
{
    [Theory]
    [InlineData("0/0")]
    [InlineData("0/01763BB8")]
    [InlineData("16/B374D848")]
    [InlineData("FFFFFFFF/FFFFFFFF")]
    [InlineData("a/bcdef0")]
    public void A_log_sequence_number_is_a_read_position(string text)
    {
        Assert.True(ReadPosition.TryParse(text, out var position));
        Assert.Equal(text, position!.Value);
        Assert.Equal(text, position.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("0")]
    [InlineData("0/")]
    [InlineData("/0")]
    [InlineData("0/0/0")]
    [InlineData("G/0")]
    [InlineData("0/1 ")]
    [InlineData(" 0/1")]
    [InlineData("0/1\n")]
    [InlineData("100000000/0")]
    [InlineData("0/100000000")]
    [InlineData("0/1, 0/2")]
    [InlineData("0/1' WITH (TIMEOUT '0'); --")]
    [InlineData("0/1'; SELECT pg_sleep(10); --")]
    [InlineData("０/１")] // full-width digits are not hex
    public void Anything_else_is_refused(string? text)
    {
        Assert.False(ReadPosition.TryParse(text, out var position));
        Assert.Null(position);
    }

    [Fact]
    public void Two_positions_with_the_same_text_are_equal()
    {
        Assert.True(ReadPosition.TryParse("0/1A", out var a));
        Assert.True(ReadPosition.TryParse("0/1A", out var b));
        Assert.Equal(a, b);
    }
}
