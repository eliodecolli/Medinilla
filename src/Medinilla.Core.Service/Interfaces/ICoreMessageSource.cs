namespace Medinilla.Core.Service.Interfaces;

internal abstract record CoreMessage;

internal sealed record ChargerReadyMessage(string ChargerId) : CoreMessage;

internal sealed record IngressMessage(byte[] Envelope) : CoreMessage;

internal interface ICoreMessageSource
{
    // Yields ingress envelopes and ready signals; neither kind may starve the other.
    // Null means nothing arrived within the backend's wait time.
    // Called by a single loop, so it does not need to be thread-safe.
    Task<CoreMessage?> ReceiveAsync(CancellationToken ct);
}
