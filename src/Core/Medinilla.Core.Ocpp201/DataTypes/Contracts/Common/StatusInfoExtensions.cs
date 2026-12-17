namespace Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;

public static class StatusInfoExtensions
{
    public static string Describe(this StatusInfo? info, object status) =>
        info is null ? $"{status}" : $"{status} ({info.ReasonCode}: {info.AdditionalInfo})";
}
