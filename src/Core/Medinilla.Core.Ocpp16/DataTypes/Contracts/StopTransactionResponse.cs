using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;

namespace Medinilla.Core.Ocpp16.DataTypes.Contracts;

public sealed class StopTransactionResponse
{
    public IdTagInfo? IdTagInfo { get; init; }
}
