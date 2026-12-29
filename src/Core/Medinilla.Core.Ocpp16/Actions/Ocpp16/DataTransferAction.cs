using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.Ocpp16.DataTypes.Contracts;
using Medinilla.Core.Ocpp16.DataTypes.Contracts.Common;
using Medinilla.Core.Routing;

namespace Medinilla.Core.Ocpp16.Actions.Ocpp16;

public sealed class DataTransferAction : IOcppAction
{
    public string ActionName => OcppActionNames.DataTransfer;

    public Task<RpcResult> Execute(OcppCallRequest call, string clientIdentifier)
    {
        call.As<DataTransferRequest>();

        return Task.FromResult(new RpcResult
        {
            Result = call.CreateResult(new DataTransferResponse
            {
                Status = DataTransferStatusEnum.UnknownVendorId,
            }),
            Error = null,
            ReturnToCS = true,
        });
    }
}
