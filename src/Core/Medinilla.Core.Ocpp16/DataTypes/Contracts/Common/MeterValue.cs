namespace Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;

public sealed class MeterValue
{
    public required DateTime Timestamp { get; init; }

    public required List<SampledValue> SampledValue { get; init; }
}
