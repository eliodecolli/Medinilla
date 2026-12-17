using Medinilla.Core.Abstractions.Transport;

namespace Medinilla.Sequencing;

internal sealed class SequencingChargerIngress(ConnectionSequencer sequencer) : IChargerIngress
{
    public Task ConnectAsync(ChargerSession session, CancellationToken ct = default)
        => sequencer.ConnectAsync(session, ct);

    public Task FrameAsync(ChargerSession session, byte[] frame, CancellationToken ct = default)
        => sequencer.FrameAsync(session, frame, ct);

    public Task DisconnectAsync(ChargerSession session, CancellationToken ct = default)
        => sequencer.DisconnectAsync(session, ct);
}
