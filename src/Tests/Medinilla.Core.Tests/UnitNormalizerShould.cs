using System.Globalization;
using Medinilla.Core.Services;

namespace Medinilla.Core.Tests;

public class UnitNormalizerShould
{
    [Theory]
    [InlineData("kWh", "1.5", "1500", "Wh")]
    [InlineData("kvarh", "1.5", "1500", "varh")]
    [InlineData("kW", "7", "7000", "W")]
    [InlineData("kVA", "7", "7000", "VA")]
    [InlineData("kvar", "7", "7000", "var")]
    [InlineData("Wh", "1.5", "1.5", "Wh")]
    [InlineData("W", "7", "7", "W")]
    [InlineData(null, "1.5", "1.5", "Wh")]
    [InlineData("Celsius", "21.5", "21.5", "Celsius")]
    public void ConvertPrefixedUnitsToTheirBaseUnit(string? unit, string value, string expectedValue, string expectedUnit)
    {
        var (normalizedValue, normalizedUnit) = UnitNormalizer.Normalize(
            decimal.Parse(value, CultureInfo.InvariantCulture),
            unit);

        Assert.Equal(decimal.Parse(expectedValue, CultureInfo.InvariantCulture), normalizedValue);
        Assert.Equal(expectedUnit, normalizedUnit);
    }
}
