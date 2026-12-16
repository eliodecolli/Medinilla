using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;

namespace Medinilla.Core.Service.Communication.Mapping;

public partial class MedinillaMapping
{
    public static RequestStartTransactionRequest MapRequestStartTransaction(
        Medinilla.Adapters.Grpc.Contracts.Service.RequestStartTransactionRequest request)
    {
        return new RequestStartTransactionRequest
        {
            EvseId = request.HasEvseId ? request.EvseId : null,
            RemoteStartId = request.RemoteStartId,
        };
    }
}