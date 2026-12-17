using Medinilla.Core.Ocpp201.DataTypes.Core;
using Medinilla.Core.Abstractions.WAMP;

namespace Medinilla.Core.Ocpp201.Commands;

public interface IOcppChargerCommand
{
    string Action { get; }

    Task<ExecutionOutcome> HandleResponse(string clientIdentifier, OcppCallResult result);
}
