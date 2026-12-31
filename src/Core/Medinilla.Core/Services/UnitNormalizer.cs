using Medinilla.Core.DataAccess.Relational.Enums;

namespace Medinilla.Core.Services;

public static class UnitNormalizer
{
    private static readonly Dictionary<string, (decimal Factor, string Unit)> Units =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["Wh"] = (1m, "Wh"),
            ["kWh"] = (1000m, "Wh"),
            ["varh"] = (1m, "varh"),
            ["kvarh"] = (1000m, "varh"),
            ["W"] = (1m, "W"),
            ["kW"] = (1000m, "W"),
            ["VA"] = (1m, "VA"),
            ["kVA"] = (1000m, "VA"),
            ["var"] = (1m, "var"),
            ["kvar"] = (1000m, "var"),
        };

    public static (decimal Value, string Unit) Normalize(
        decimal value,
        string? unit,
        Measurand measurand,
        int multiplier = 0)
    {
        var steps = Math.Min(Math.Abs((long)multiplier), 57);
        for (var i = 0; i < steps; i++)
        {
            value = multiplier > 0 ? value * 10m : value / 10m;
        }

        if (string.IsNullOrWhiteSpace(unit))
        {
            return (value, IsEnergy(measurand) ? "Wh" : string.Empty);
        }

        if (!Units.TryGetValue(unit, out var normalization))
        {
            return (value, unit);
        }

        return (value * normalization.Factor, normalization.Unit);
    }

    // Wh is the protocols' default unit for energy only.
    private static bool IsEnergy(Measurand measurand) =>
        measurand.ToString().StartsWith("Energy", StringComparison.Ordinal);
}
