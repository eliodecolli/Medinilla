using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;

namespace Medinilla.Adapters.Grpc.Mapping;

public partial class MedinillaMapping
{
    public static RequestStopTransactionRequest MapRequestStopTransaction(
        Medinilla.Adapters.Grpc.Contracts.Service.RequestStopTransactionRequest request)
    {
        return new RequestStopTransactionRequest
        {
            TransactionId = request.TransactionId,
        };
    }
}