using Medinilla.Core.Ocpp201.Interfaces;
using Medinilla.Core.Abstractions.WAMP;

namespace Medinilla.Core.Ocpp201.Actions;

public interface IOcppAction
{
    string ActionName { get; }

    Task<RpcResult> Execute(OcppCallRequest call, string clientIdentifier);
}
