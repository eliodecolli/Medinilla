using Grpc.Core;
using Medinilla.Core.Ocpp201.Contracts;
using Medinilla.Adapters.Grpc.Contracts.Query;
using Medinilla.Core.Ocpp201.Interfaces.Services;
using Medinilla.Core.Service.Communication.Mapping;
using Medinilla.Core.Ocpp201.v1.Exceptions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Medinilla.Core.Service.Communication;

internal sealed class MedinillaQueryGrpc(
    ILogger<MedinillaQueryGrpc> log,
    IServiceProvider serviceProvider) : QueryService.QueryServiceBase
{
    public override async Task<GetChargerResponse> GetCharger(GetChargerRequest request, ServerCallContext context)
    {
        if (string.IsNullOrWhiteSpace(request.ClientIdentifier))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "client_identifier is required"));
        }

        using var scope = serviceProvider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IChargerService>();

        ChargerReadModel charger;
        try
        {
            charger = await service.GetByClientIdentifier(request.ClientIdentifier);
        }
        catch (ChargerNotFoundException)
        {
            throw new RpcException(new Status(StatusCode.NotFound, $"Charger not found: {request.ClientIdentifier}"));
        }

        log.LogInformation("Query GetCharger ci={ci}", request.ClientIdentifier);

        return new GetChargerResponse
        {
            Charger = MedinillaMapping.MapCharger(charger),
        };
    }

    public override async Task<ListChargersResponse> ListChargers(ListChargersRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.AccountId, out var accountId) || accountId == Guid.Empty)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "account_id must be a valid, non-empty GUID"));
        }

        using var scope = serviceProvider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IChargerService>();

        var chargers = await service.ListPaged(request.Offset, request.Limit, accountId);

        log.LogInformation("Query ListChargers account={a} offset={o} limit={l} returned={n}",
            accountId, request.Offset, request.Limit, chargers.Count);

        var response = new ListChargersResponse();
        response.Chargers.AddRange(chargers.Select(MedinillaMapping.MapCharger));
        return response;
    }

    // ListTransactionSnapshots RPC removed in the transaction-handling rewrite.
}
