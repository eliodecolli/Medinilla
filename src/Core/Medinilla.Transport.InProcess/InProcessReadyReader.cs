using System.Threading.Channels;

namespace Medinilla.Transport.InProcess;

public sealed class InProcessReadyReader(ChannelReader<string> reader)
{
    public ValueTask<string> ReadAsync(CancellationToken ct = default) => reader.ReadAsync(ct);
}
