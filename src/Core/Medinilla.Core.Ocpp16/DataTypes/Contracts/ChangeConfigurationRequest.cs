namespace Medinilla.Core.Ocpp16.DataTypes.Contracts;

public sealed class ChangeConfigurationRequest
{
    public required string Key { get; init; }

    public required string Value { get; init; }
}
