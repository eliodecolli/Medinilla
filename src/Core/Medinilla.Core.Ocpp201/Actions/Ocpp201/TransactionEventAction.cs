using Medinilla.Core.Ocpp201.Interfaces.Services;
using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Abstractions.WAMP;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Medinilla.Core.Routing;

namespace Medinilla.Core.Ocpp201.Actions.Ocpp201;

public sealed class TransactionEventAction(
    ILogger<TransactionEventAction> logger,
    ITransactionService service,
    [FromKeyedServices] OcppProtocolProfile profile) : IOcppAction
{
    public string ActionName => OcppActionNames.TransactionEvent;

    public async Task<RpcResult> Execute(OcppCallRequest call, string clientIdentifier)
    {
        var request = call.As<TransactionEventRequest>();
        logger.LogInformation(
            "{ClientIdentifier}: Received transaction event {EventType} for transaction {TransactionId}, sequence {SeqNo}.",
            clientIdentifier, request.EventType, request.TransactionInfo?.TransactionId, request.SeqNo);

        if (string.IsNullOrWhiteSpace(request.TransactionInfo?.TransactionId))
        {
            logger.LogWarning(
                "{ClientIdentifier}: Transaction event is missing a transaction ID.",
                clientIdentifier);
            return new RpcResult
            {
                Error = call.CreateErrorResult<TransactionEventResponse>(
                    profile.Errors.OccurrenceConstraintViolation,
                    "TransactionId is missing or blank"),
            };
        }

        var ingestion = await service.IngestEvent(clientIdentifier, request);
        
        return new RpcResult()
        {
            Result = call.CreateResult(ingestion.Response),
            ReturnToCS = true,
        };
    }
}
