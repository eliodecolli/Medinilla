using Medinilla.Core.Abstractions.Transport;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Medinilla.Sequencing;

public sealed class OcppJMessageQueue(
    OcppJSequencingOptions options,
    TimeProvider timeProvider,
    ILogger<OcppJMessageQueue>? logger = null) : IOcppMessageQueue
{
    private const string Disconnected = "Error contacting charging station";

    private readonly Lock _lock = new();
    private readonly ILogger _logger = logger ?? NullLogger<OcppJMessageQueue>.Instance;
    private readonly Lane _inbound = new();
    private readonly Lane _outbound = new();
    private bool _closed;

    public OcppJMessageQueue(IOptions<OcppJSequencingOptions> options, TimeProvider timeProvider, ILogger<OcppJMessageQueue>? logger = null)
        : this(options.Value, timeProvider, logger)
    {
    }

    public TimeSpan SweepInterval => options.SweepInterval;

    public OcppQueueActions FromCharger(byte[] frame)
        => Route(frame, callLane: _inbound, replyLane: _outbound, callLimit: options.InboundQueueLimit, fromCharger: true);

    public OcppQueueActions FromCore(byte[] frame)
        => Route(frame, callLane: _outbound, replyLane: _inbound, callLimit: int.MaxValue, fromCharger: false);

    public OcppQueueActions Sweep()
    {
        var actions = new Actions();
        lock (_lock)
        {
            if (_closed)
            {
                return OcppQueueActions.None;
            }

            var now = timeProvider.GetUtcNow();
            if (_inbound.Expire(now, options.CallTimeout, out _, out var nextIn))
            {
                actions.Core(nextIn);
            }

            if (_outbound.Expire(now, options.CallTimeout, out var timedOut, out var nextOut))
            {
                actions.Core(OcppJFrame.BuildCallError(timedOut!, "Timed out"));
                actions.Charger(nextOut);
            }
        }

        return actions.Build();
    }

    public OcppQueueActions Close()
    {
        var actions = new Actions();
        lock (_lock)
        {
            if (_closed)
            {
                return OcppQueueActions.None;
            }

            _closed = true;
            foreach (var id in _outbound.Drain())
            {
                actions.Core(OcppJFrame.BuildCallError(id, Disconnected));
            }

            _inbound.Drain();
        }

        return actions.Build();
    }

    // A CALL takes its own direction's lane; a reply frees the opposite direction's lane and releases its next CALL.
    private OcppQueueActions Route(byte[] frame, Lane callLane, Lane replyLane, int callLimit, bool fromCharger)
    {
        var actions = new Actions();
        var parsed = OcppJFrame.TryReadHeader(frame, out var header);

        lock (_lock)
        {
            if (_closed)
            {
                return OcppQueueActions.None;
            }

            if (!parsed)
            {
                return Forward(actions, frame, fromCharger).Build();
            }

            var now = timeProvider.GetUtcNow();
            switch (header.Kind)
            {
                case OcppJMessageKind.Call:
                    switch (callLane.Offer(header.Id, frame, now, callLimit))
                    {
                        case Offer.InFlight:
                            Forward(actions, frame, fromCharger);
                            break;
                        case Offer.Full:
                            actions.Charger(OcppJFrame.BuildCallError(header.Id, "Inbound queue full."));
                            break;
                    }

                    break;

                case OcppJMessageKind.CallResult:
                case OcppJMessageKind.CallError:
                    if (!replyLane.Complete(header.Id, now, out var next))
                    {
                        _logger.LogWarning("Dropping unmatched reply {MessageId}", header.Id);
                        break;
                    }

                    Forward(actions, frame, fromCharger);
                    Forward(actions, next, !fromCharger);
                    break;
            }
        }

        return actions.Build();
    }

    private static Actions Forward(Actions actions, byte[]? frame, bool fromCharger)
        => fromCharger ? actions.Core(frame) : actions.Charger(frame);

    private enum Offer { InFlight, Buffered, Full }

    private sealed class Lane
    {
        private readonly Queue<(string Id, byte[] Frame)> _pending = new();
        private string? _id;
        private DateTimeOffset _since;

        public Offer Offer(string id, byte[] frame, DateTimeOffset now, int limit)
        {
            if (_id is null)
            {
                (_id, _since) = (id, now);
                return Sequencing.OcppJMessageQueue.Offer.InFlight;
            }

            if (_pending.Count >= limit)
            {
                return Sequencing.OcppJMessageQueue.Offer.Full;
            }

            _pending.Enqueue((id, frame));
            return Sequencing.OcppJMessageQueue.Offer.Buffered;
        }

        public bool Complete(string id, DateTimeOffset now, out byte[]? next)
        {
            next = null;
            if (!string.Equals(_id, id, StringComparison.Ordinal))
            {
                return false;
            }

            next = Advance(now);
            return true;
        }

        public bool Expire(DateTimeOffset now, TimeSpan timeout, out string? expired, out byte[]? next)
        {
            expired = _id;
            next = null;
            if (_id is null || now - _since < timeout)
            {
                return false;
            }

            next = Advance(now);
            return true;
        }

        public List<string> Drain()
        {
            var ids = new List<string>();
            if (_id is not null)
            {
                ids.Add(_id);
            }

            ids.AddRange(_pending.Select(p => p.Id));
            _pending.Clear();
            _id = null;
            return ids;
        }

        private byte[]? Advance(DateTimeOffset now)
        {
            if (!_pending.TryDequeue(out var next))
            {
                _id = null;
                return null;
            }

            (_id, _since) = (next.Id, now);
            return next.Frame;
        }
    }

    private sealed class Actions
    {
        private List<byte[]>? _toCore;
        private List<byte[]>? _toCharger;

        public Actions Core(byte[]? frame)
        {
            if (frame is not null)
            {
                (_toCore ??= []).Add(frame);
            }

            return this;
        }

        public Actions Charger(byte[]? frame)
        {
            if (frame is not null)
            {
                (_toCharger ??= []).Add(frame);
            }

            return this;
        }

        public OcppQueueActions Build()
            => _toCore is null && _toCharger is null
                ? OcppQueueActions.None
                : new OcppQueueActions(_toCore ?? [], _toCharger ?? []);
    }
}
