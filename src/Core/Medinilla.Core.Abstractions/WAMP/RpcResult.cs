namespace Medinilla.Core.Abstractions.WAMP;

public sealed class RpcResult
{
    public OcppCallError? Error { get; set; }

    public OcppCallResult? Result { get; set; }

    public bool ReturnToCS { get; set; } = false;
}
