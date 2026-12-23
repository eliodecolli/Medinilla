namespace Medinilla.Core.Abstractions.Transport;

public sealed record OcppQueueActions(IReadOnlyList<byte[]> ToCore, IReadOnlyList<byte[]> ToCharger)
{
    public static readonly OcppQueueActions None = new([], []);
}

public interface IOcppMessageQueue
{
    TimeSpan SweepInterval { get; }

    OcppQueueActions FromCharger(byte[] frame);

    OcppQueueActions FromCore(byte[] frame);

    OcppQueueActions Sweep();

    OcppQueueActions Close();
}
