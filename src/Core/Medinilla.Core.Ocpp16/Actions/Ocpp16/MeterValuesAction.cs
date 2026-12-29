using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.Ocpp16.DataTypes.Contracts;
using Medinilla.Core.Ocpp16.Interfaces.Services;
using Medinilla.Core.Routing;
using Microsoft.Extensions.Logging;

namespace Medinilla.Core.Ocpp16.Actions.Ocpp16;

public sealed class MeterValuesAction(
    ITransactionService service,
    ILogger<MeterValuesAction> logger) : IOcppAction
{
    public string ActionName => OcppActionNames.MeterValues;

    public async Task<RpcResult> Execute(OcppCallRequest call, string clientIdentifier)
    {
        var request = call.As<MeterValuesRequest>();
        try
        {
            var response = await service.MeterValues(clientIdentifier, request);
            return new RpcResult
            {
                Result = call.CreateResult(response),
                Error = null,
                ReturnToCS = true,
            };
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Error while processing MeterValues request from {ClientIdentifier}.",
                clientIdentifier);
            return InternalError(call, clientIdentifier);
        }
    }

    private static RpcResult InternalError(OcppCallRequest call, string clientIdentifier) => new()
    {
        Error = call.CreateErrorResult<MeterValuesResponse>(
            OcppCallError.ErrorCodes.InternalError,
            $"Could not process MeterValues request for {clientIdentifier}."),
        Result = null,
        ReturnToCS = true,
    };
}
