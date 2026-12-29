using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.Services;

namespace Medinilla.Core.Routing;

public interface IOcppChargerCommand
{
    string Action { get; }

    Task<ExecutionOutcome> HandleResponse(string clientIdentifier, OcppCallResult result);

    Task HandleError(string clientIdentifier, OcppCallError error) => Task.CompletedTask;
}
