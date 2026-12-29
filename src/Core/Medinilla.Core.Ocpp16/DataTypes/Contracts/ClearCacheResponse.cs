using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;

namespace Medinilla.Core.Ocpp16.DataTypes.Contracts;

public sealed class ClearCacheResponse
{
    public ClearCacheStatusEnum Status { get; init; } = ClearCacheStatusEnum.Unknown;
}
