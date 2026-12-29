namespace Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;

public sealed class SampledValue
{
    public required string Value { get; init; }

    public string? Context { get; init; }

    public string? Format { get; init; }

    public string? Measurand { get; init; }

    public string? Phase { get; init; }

    public string? Location { get; init; }

    public string? Unit { get; init; }
}
