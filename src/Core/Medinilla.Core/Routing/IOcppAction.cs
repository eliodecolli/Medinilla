using Medinilla.Core.Abstractions.WAMP;

namespace Medinilla.Core.Routing;

public interface IOcppAction
{
    string ActionName { get; }

    Task<RpcResult> Execute(OcppCallRequest call, string clientIdentifier);
}
