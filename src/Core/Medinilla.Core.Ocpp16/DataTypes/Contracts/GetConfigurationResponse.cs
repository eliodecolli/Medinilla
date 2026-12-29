using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;

namespace Medinilla.Core.Ocpp16.DataTypes.Contracts;

public sealed class GetConfigurationResponse
{
    public List<ConfigurationKey>? ConfigurationKey { get; init; }

    public List<string>? UnknownKey { get; init; }
}
