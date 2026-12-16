using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;

namespace Medinilla.Core.Ocpp201.DataTypes.Contracts;

public sealed class RequestStartTransactionRequest
{
    public int? EvseId { get; set; }

    public IdToken? GroupIdToken { get; set; }

    public IdToken IdToken { get; set; }

    public int RemoteStartId { get; set; }
}