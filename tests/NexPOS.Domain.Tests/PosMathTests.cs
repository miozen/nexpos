using NexPOS.Domain.Shared;
using Xunit;

namespace NexPOS.Domain.Tests;

public sealed class PosMathTests
{
    [Theory]
    [InlineData("2.345", 2, "2.35")]
    [InlineData("2.344", 2, "2.34")]
    [InlineData("-2.345", 2, "-2.35")]
    [InlineData("-2.344", 2, "-2.34")]
    [InlineData("0.005", 2, "0.01")]
    [InlineData("-0.005", 2, "-0.01")]
    [InlineData("1.2345", 3, "1.235")]
    [InlineData("-1.2345", 3, "-1.235")]
    public void RoundHalfUp_MatchesJavaHalfUpForPositiveAndNegativeMidpoints(
        string inputText,
        int decimals,
        string expectedText)
    {
        var input = decimal.Parse(inputText, global::System.Globalization.CultureInfo.InvariantCulture);
        var expected = decimal.Parse(expectedText, global::System.Globalization.CultureInfo.InvariantCulture);

        var actual = PosMath.RoundHalfUp(input, decimals);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void FixedPointConversions_PreserveMoneyScale2AndQuantityScale3()
    {
        Assert.Equal(12345L, PosMath.ToCents(123.454m));
        Assert.Equal(12346L, PosMath.ToCents(123.455m));
        Assert.Equal(-12346L, PosMath.ToCents(-123.455m));
        Assert.Equal(123.45m, PosMath.FromCents(12345L));

        Assert.Equal(5125L, PosMath.ToMilliUnits(5.1254m));
        Assert.Equal(5126L, PosMath.ToMilliUnits(5.1255m));
        Assert.Equal(5.125m, PosMath.FromMilliUnits(5125L));
    }

    [Fact]
    public void FixedPointConversions_RejectInvalidScaleOrOverflow()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PosMath.RoundHalfUp(1m, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => PosMath.RoundHalfUp(1m, 7));
        Assert.Throws<ArgumentOutOfRangeException>(() => PosMath.ToFixedInt(1m, 5));
        Assert.Throws<OverflowException>(() => PosMath.ToCents(decimal.MaxValue));
    }
}
