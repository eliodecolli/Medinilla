using Medinilla.Core.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Medinilla.Core.Services;

public sealed class ChargerCommandService(
    IIdTokenService tokenService,
    IServiceProvider serviceProvider,
    IEnumerable<OcppProtocolRegistration> registrations) : IChargerCommandService
{
    private readonly OcppProtocolProfile[] _profiles =
        registrations.Select(registration => registration.Profile).ToArray();

    public async Task<ChargerStartResult> StartAsync(ChargerStartCommand command)
    {
        var operations = ResolveOperations();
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

    public Task StopAsync(ChargerStopRequest request) =>
        ResolveOperations().StopAsync(request);

    public Task ResetAsync(ChargerResetRequest request) =>
        ResolveOperations().ResetAsync(request);

    private IChargerOperations ResolveOperations()
    {
        if (_profiles.Length == 0)
        {
            throw new InvalidOperationException("No OCPP protocol is registered.");
        }

        if (_profiles.Length > 1)
        {
            throw new InvalidOperationException(
                "More than one OCPP protocol is registered and the charger route has no protocol yet.");
        }

        return serviceProvider.GetRequiredKeyedService<IChargerOperations>(_profiles[0].Name);
    }
}
