using System.Globalization;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.Services;

namespace Medinilla.Core.Tests;

public class UnitNormalizerShould
{
    [Theory]
    [InlineData("kWh", "1.5", Measurand.EnergyActiveImportRegister, "1500", "Wh")]
    [InlineData("kvarh", "1.5", Measurand.EnergyReactiveImportRegister, "1500", "varh")]
    [InlineData("kW", "7", Measurand.PowerActiveImport, "7000", "W")]
    [InlineData("kVA", "7", Measurand.PowerActiveImport, "7000", "VA")]
    [InlineData("kvar", "7", Measurand.PowerReactiveImport, "7000", "var")]
    [InlineData("Wh", "1.5", Measurand.EnergyActiveImportRegister, "1.5", "Wh")]
    [InlineData("W", "7", Measurand.PowerActiveImport, "7", "W")]
    [InlineData(null, "1.5", Measurand.EnergyActiveImportRegister, "1.5", "Wh")]
    [InlineData(null, "230", Measurand.Voltage, "230", "")]
    [InlineData("Celsius", "21.5", Measurand.Temperature, "21.5", "Celsius")]
    public void ConvertPrefixedUnitsToTheirBaseUnit(
        string? unit,
        string value,
        Measurand measurand,
        string expectedValue,
        string expectedUnit)
    {
        var (normalizedValue, normalizedUnit) = UnitNormalizer.Normalize(
            decimal.Parse(value, CultureInfo.InvariantCulture),
            unit,
            measurand);

        Assert.Equal(decimal.Parse(expectedValue, CultureInfo.InvariantCulture), normalizedValue);
        Assert.Equal(expectedUnit, normalizedUnit);
    }
}
