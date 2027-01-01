using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Abstractions.WAMP;

namespace Medinilla.Transport.InProcess.Tests;

public sealed class FakeCallRouter : IOcppCallRouter
{
    private readonly object _lock = new();
    private readonly List<IngressFrame> _frames = [];
    private readonly List<(string ChargerId, OcppCallRequest Request)> _submittedCalls = [];

    public IReadOnlyList<IngressFrame> Frames
    {
        get { lock (_lock) return _frames.ToList(); }
    }

    public IReadOnlyList<(string ChargerId, OcppCallRequest Request)> SubmittedCalls
    {
        get { lock (_lock) return _submittedCalls.ToList(); }
    }

    public Task HandleFrameAsync(IngressFrame frame, CancellationToken ct = default)
    {
        lock (_lock)
        {
            _frames.Add(frame);
        }

        return Task.CompletedTask;
    }

    public Task EnsureReachableAsync(string chargerId, OcppCallRequest request, CancellationToken ct = default) =>
        Task.CompletedTask;

    public Task SubmitCallAsync(string chargerId, OcppCallRequest request, CancellationToken ct = default)
    {
        lock (_lock)
        {
            _submittedCalls.Add((chargerId, request));
        }

        return Task.CompletedTask;
    }
}
