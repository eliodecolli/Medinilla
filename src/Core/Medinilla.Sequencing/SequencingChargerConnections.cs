using Medinilla.Core.Abstractions.Transport;

namespace Medinilla.Sequencing;

internal sealed class SequencingChargerConnections(ConnectionSequencer sequencer) : IChargerConnections
{
    public Task<bool> SendAsync(string chargerId, string connectionId, byte[] frame, CancellationToken ct = default)
        => sequencer.SendAsync(chargerId, connectionId, frame, ct);
}
