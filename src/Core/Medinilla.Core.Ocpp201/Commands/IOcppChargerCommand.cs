using Medinilla.Core.Ocpp201.Interfaces.Services;
using Medinilla.Core.Abstractions.WAMP;

namespace Medinilla.Core.Ocpp201.Commands;

public interface IOcppChargerCommand
{
    string Action { get; }

    Task HandleResponse(string clientIdentifier, OcppCallResult result, ICommandExecutionService executionService);

    Task HandleError(string clientIdentifier, OcppCallError error, ICommandExecutionService executionService);
}
