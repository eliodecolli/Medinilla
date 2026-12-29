using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Exceptions;
using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.Core.Services;

public sealed class ChargerCommandService(
    IIdTokenService tokenService,
    IServiceProvider serviceProvider,
    IChargerRouteTable routeTable) : IChargerCommandService
{
    public async Task<ChargerStartResult> StartAsync(ChargerStartCommand command)
    {
        var operations = await ResolveOperationsAsync(command.ClientIdentifier);
        operations.CheckStart(command);
        var token = await tokenService.GenerateCentralToken(
            command.ClientIdentifier,
            command.AuthorizationUserId,
            command.DurationSeconds,
            command.MessageId);

        await operations.StartAsync(new ChargerStartRequest(
            command.ClientIdentifier,
            command.EvseId,
            command.ConnectorId,
            command.RemoteStartId,
            token,
            command.MessageId));

        return new ChargerStartResult(token, command.MessageId);
    }

    public async Task StopAsync(ChargerStopRequest request) =>
        await (await ResolveOperationsAsync(request.ClientIdentifier)).StopAsync(request);

    public async Task ResetAsync(ChargerResetRequest request) =>
        await (await ResolveOperationsAsync(request.ClientIdentifier)).ResetAsync(request);

    private async Task<IChargerOperations> ResolveOperationsAsync(string clientIdentifier)
    {
        var route = await routeTable.GetAsync(clientIdentifier)
            ?? throw new ChargerNotConnectedException(clientIdentifier);

        return serviceProvider.GetKeyedService<IChargerOperations>(route.Protocol)
            ?? throw new OcppProtocolNotSupportedException(
                route.Protocol,
                $"Charger operations are not supported for OCPP protocol '{route.Protocol}'.");
    }
}
