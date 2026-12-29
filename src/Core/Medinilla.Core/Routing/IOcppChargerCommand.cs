using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.Services;

namespace Medinilla.Core.Routing;

public interface IOcppChargerCommand
{
    string Action { get; }

    // True when a charger may repeat a secret in its error text. Only the error code is then logged and stored.
    bool HidesErrorText => false;

    Task<ExecutionOutcome> HandleResponse(string clientIdentifier, OcppCallResult result);

    Task HandleError(string clientIdentifier, OcppCallError error) => Task.CompletedTask;
}
