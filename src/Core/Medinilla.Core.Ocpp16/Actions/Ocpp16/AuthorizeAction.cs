using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.Ocpp16.DataTypes.Contracts;
using Medinilla.Core.Ocpp16.Interfaces.Services;
using Medinilla.Core.Routing;
using Microsoft.Extensions.Logging;

namespace Medinilla.Core.Ocpp16.Actions.Ocpp16;

public sealed class AuthorizeAction(
    ITransactionService service,
    ILogger<AuthorizeAction> logger) : IOcppAction
{
    public string ActionName => OcppActionNames.Authorize;

    public async Task<RpcResult> Execute(OcppCallRequest call, string clientIdentifier)
    {
        var request = call.As<AuthorizeRequest>();
        try
        {
            var response = await service.Authorize(clientIdentifier, request);
            return new RpcResult
            {
                Result = call.CreateResult(response),
                Error = null,
                ReturnToCS = true,
            };
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error while processing Authorize request from {ClientIdentifier}.", clientIdentifier);
            return InternalError(call, clientIdentifier);
        }
    }

    private static RpcResult InternalError(OcppCallRequest call, string clientIdentifier) => new()
    {
        Error = call.CreateErrorResult<AuthorizeResponse>(
            OcppCallError.ErrorCodes.InternalError,
            $"Could not process Authorize request for {clientIdentifier}."),
        Result = null,
        ReturnToCS = true,
    };
}
