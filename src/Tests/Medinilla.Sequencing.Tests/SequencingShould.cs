using Medinilla.Core.Abstractions.Transport;
using System.Threading.Channels;

namespace Medinilla.Sequencing.Tests;

public class SequencingShould
{
    private static byte[] Call(string id, string action = "Action") => TestFrames.Call(id, action);
    private static byte[] Result(string id) => TestFrames.Result(id);
    private static byte[] Error(string id) => TestFrames.Error(id);
    private static string CallText(string id) => TestFrames.CallText(id);
    private static string ResultText(string id) => TestFrames.ResultText(id);
    private static string ErrorText(string id) => TestFrames.ErrorText(id);
    private static ChargerSession Session(string chargerId = "charger-1", string connectionId = "conn-1")
        => SequencerHarness.Session(chargerId, connectionId);

    [Fact]
    public async Task Hold_second_inbound_call_until_core_reply_is_sent_then_forward_in_order()
    {
        var harness = new SequencerHarness();
        var session = Session();
        await harness.Sequencer.ConnectAsync(session);

        await harness.Sequencer.FrameAsync(session, Call("in1"));
        await harness.Sequencer.FrameAsync(session, Call("in2"));

        var replyEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseReply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        harness.Connections.OnSendAsync = async (_, _, frame) =>
        {
            if (TestFrames.MessageType(frame) == 3 && TestFrames.MessageId(frame) == "in1")
            {
                replyEntered.TrySetResult();
                await releaseReply.Task;
            }

            return true;
        };

        var replyTask = harness.Sequencer.SendAsync(session.ChargerId, session.ConnectionId, Result("in1"));
        await replyEntered.Task;

        Assert.Equal(new[] { CallText("in1") }, harness.Ingress.Frames.Select(f => f.Frame).ToArray());

        releaseReply.SetResult();
        Assert.True(await replyTask);
        Assert.Equal(
            new[] { CallText("in1"), CallText("in2") },
            harness.Ingress.Frames.Select(f => f.Frame).ToArray());

        harness.Connections.OnSendAsync = null;

        await harness.Sequencer.FrameAsync(session, Call("in3"));
        await harness.Sequencer.FrameAsync(session, Call("in4"));

        await harness.Sequencer.SendAsync(session.ChargerId, session.ConnectionId, Result("in2"));
        Assert.Equal(
            new[] { CallText("in1"), CallText("in2"), CallText("in3") },
            harness.Ingress.Frames.Select(f => f.Frame).ToArray());

        await harness.Sequencer.SendAsync(session.ChargerId, session.ConnectionId, Result("in3"));
        Assert.Equal(
            new[] { CallText("in1"), CallText("in2"), CallText("in3"), CallText("in4") },
            harness.Ingress.Frames.Select(f => f.Frame).ToArray());
    }

    [Fact]
    public async Task Write_generic_error_to_socket_when_inbound_queue_is_full()
    {
        var harness = new SequencerHarness(new OcppJSequencingOptions { InboundQueueLimit = 2 });
        var session = Session();
        await harness.Sequencer.ConnectAsync(session);

        await harness.Sequencer.FrameAsync(session, Call("in1"));
        await harness.Sequencer.FrameAsync(session, Call("in2"));
        await harness.Sequencer.FrameAsync(session, Call("in3"));
        await harness.Sequencer.FrameAsync(session, Call("in4"));

        Assert.Equal(new[] { CallText("in1") }, harness.Ingress.Frames.Select(f => f.Frame).ToArray());
        Assert.Equal(
            new[] { TestFrames.ExpectedError("in4", "Inbound queue full.") },
            harness.Connections.Sends.Select(s => s.Frame).ToArray());
    }

    [Fact]
    public async Task Send_outbound_calls_one_at_a_time_in_submit_order()
    {
        var harness = new SequencerHarness();
        var session = Session();
        await harness.Sequencer.ConnectAsync(session);

        Assert.True(await harness.Sequencer.SendAsync(session.ChargerId, session.ConnectionId, Call("out1")));
        Assert.True(await harness.Sequencer.SendAsync(session.ChargerId, session.ConnectionId, Call("out2")));
        Assert.True(await harness.Sequencer.SendAsync(session.ChargerId, session.ConnectionId, Call("out3")));

        Assert.Equal(new[] { CallText("out1") }, harness.Connections.Sends.Select(s => s.Frame).ToArray());
        Assert.Empty(harness.Ingress.Frames);

        await harness.Sequencer.FrameAsync(session, Result("out1"));
        Assert.Equal(
            new[] { CallText("out1"), CallText("out2") },
            harness.Connections.Sends.Select(s => s.Frame).ToArray());
        Assert.Equal(new[] { ResultText("out1") }, harness.Ingress.Frames.Select(f => f.Frame).ToArray());

        await harness.Sequencer.FrameAsync(session, Result("out2"));
        Assert.Equal(
            new[] { CallText("out1"), CallText("out2"), CallText("out3") },
            harness.Connections.Sends.Select(s => s.Frame).ToArray());
        Assert.Equal(
            new[] { ResultText("out1"), ResultText("out2") },
            harness.Ingress.Frames.Select(f => f.Frame).ToArray());
    }

    [Fact]
    public async Task Drop_mismatched_replies_from_charger_to_outbound_call()
    {
        var harness = new SequencerHarness();
        var session = Session();
        await harness.Sequencer.ConnectAsync(session);

        await harness.Sequencer.SendAsync(session.ChargerId, session.ConnectionId, Call("out1"));
        await harness.Sequencer.FrameAsync(session, Result("wrong"));

        Assert.Empty(harness.Ingress.Frames);
        Assert.Equal(new[] { CallText("out1") }, harness.Connections.Sends.Select(s => s.Frame).ToArray());

        await harness.Sequencer.FrameAsync(session, Result("out1"));
        Assert.Equal(new[] { ResultText("out1") }, harness.Ingress.Frames.Select(f => f.Frame).ToArray());
    }

    [Fact]
    public async Task Drop_mismatched_replies_from_core_to_inbound_call()
    {
        var harness = new SequencerHarness();
        var session = Session();
        await harness.Sequencer.ConnectAsync(session);

        await harness.Sequencer.FrameAsync(session, Call("in1"));
        Assert.False(await harness.Sequencer.SendAsync(session.ChargerId, session.ConnectionId, Result("wrong")));

        Assert.Empty(harness.Connections.Sends);
        Assert.Equal(new[] { CallText("in1") }, harness.Ingress.Frames.Select(f => f.Frame).ToArray());

        Assert.True(await harness.Sequencer.SendAsync(session.ChargerId, session.ConnectionId, Result("in1")));
        Assert.Equal(new[] { ResultText("in1") }, harness.Connections.Sends.Select(s => s.Frame).ToArray());
    }

    [Fact]
    public async Task Keep_inbound_and_outbound_lanes_independent()
    {
        var harness = new SequencerHarness();
        var session = Session();
        await harness.Sequencer.ConnectAsync(session);

        Assert.True(await harness.Sequencer.SendAsync(session.ChargerId, session.ConnectionId, Call("out1")));

        await harness.Sequencer.FrameAsync(session, Call("in1"));
        Assert.Equal(new[] { CallText("in1") }, harness.Ingress.Frames.Select(f => f.Frame).ToArray());

        Assert.True(await harness.Sequencer.SendAsync(session.ChargerId, session.ConnectionId, Result("in1")));
        Assert.Equal(
            new[] { CallText("out1"), ResultText("in1") },
            harness.Connections.Sends.Select(s => s.Frame).ToArray());

        await harness.Sequencer.FrameAsync(session, Result("out1"));
        Assert.Equal(
            new[] { CallText("in1"), ResultText("out1") },
            harness.Ingress.Frames.Select(f => f.Frame).ToArray());
    }

    [Fact]
    public async Task Clear_inbound_lane_and_hand_over_after_inbound_timeout()
    {
        var harness = new SequencerHarness();
        var session = Session();
        await harness.Sequencer.ConnectAsync(session);

        await harness.Sequencer.FrameAsync(session, Call("in1"));
        await harness.Sequencer.FrameAsync(session, Call("in2"));

        harness.Time.Advance(harness.Options.CallTimeout - TimeSpan.FromSeconds(1));
        await harness.Sequencer.SweepAsync();
        Assert.Equal(new[] { CallText("in1") }, harness.Ingress.Frames.Select(f => f.Frame).ToArray());

        harness.Time.Advance(TimeSpan.FromSeconds(1));
        await harness.Sequencer.SweepAsync();
        Assert.Equal(
            new[] { CallText("in1"), CallText("in2") },
            harness.Ingress.Frames.Select(f => f.Frame).ToArray());
        Assert.Empty(harness.Connections.Sends);
    }

    [Fact]
    public async Task Forward_timed_out_error_then_hand_over_after_outbound_timeout()
    {
        var harness = new SequencerHarness();
        var session = Session();
        await harness.Sequencer.ConnectAsync(session);

        Assert.True(await harness.Sequencer.SendAsync(session.ChargerId, session.ConnectionId, Call("out1")));
        Assert.True(await harness.Sequencer.SendAsync(session.ChargerId, session.ConnectionId, Call("out2")));

        harness.Time.Advance(harness.Options.CallTimeout);
        await harness.Sequencer.SweepAsync();

        Assert.Equal(
            new[] { TestFrames.ExpectedError("out1", "Timed out") },
            harness.Ingress.Frames.Select(f => f.Frame).ToArray());
        Assert.Equal(
            new[] { CallText("out1"), CallText("out2") },
            harness.Connections.Sends.Select(s => s.Frame).ToArray());

        var events = harness.Log.Events.ToList();
        var syntheticIndex = events.IndexOf($"ingress.frame:{TestFrames.ExpectedError("out1", "Timed out")}");
        var nextSendIndex = events.IndexOf($"connections.send:{CallText("out2")}");
        Assert.True(syntheticIndex >= 0);
        Assert.True(nextSendIndex > syntheticIndex);
    }

    [Fact]
    public async Task Disconnect_errors_outbound_calls_drops_queued_inbound_then_forwards_disconnect()
    {
        var harness = new SequencerHarness();
        var session = Session();
        await harness.Sequencer.ConnectAsync(session);

        await harness.Sequencer.SendAsync(session.ChargerId, session.ConnectionId, Call("out1"));
        await harness.Sequencer.SendAsync(session.ChargerId, session.ConnectionId, Call("out2"));
        await harness.Sequencer.SendAsync(session.ChargerId, session.ConnectionId, Call("out3"));

        await harness.Sequencer.FrameAsync(session, Call("in1"));
        await harness.Sequencer.FrameAsync(session, Call("in2"));
        await harness.Sequencer.FrameAsync(session, Call("in3"));

        await harness.Sequencer.DisconnectAsync(session);

        var ingressFrames = harness.Ingress.Frames.Select(f => f.Frame).ToArray();
        Assert.Equal(
            new[]
            {
                CallText("in1"),
                TestFrames.ExpectedError("out1", "Error contacting charging station"),
                TestFrames.ExpectedError("out2", "Error contacting charging station"),
                TestFrames.ExpectedError("out3", "Error contacting charging station"),
            },
            ingressFrames);
        Assert.DoesNotContain(ingressFrames, frame => frame.Contains("in2") || frame.Contains("in3"));
        Assert.Equal(new[] { CallText("out1") }, harness.Connections.Sends.Select(s => s.Frame).ToArray());
        Assert.Single(harness.Ingress.Disconnects);

        var events = harness.Log.Events.ToList();
        var lastErrorIndex = events.IndexOf(
            $"ingress.frame:{TestFrames.ExpectedError("out3", "Error contacting charging station")}");
        var disconnectIndex = events.IndexOf($"ingress.disconnect:{session.ChargerId}/{session.ConnectionId}");
        Assert.True(lastErrorIndex >= 0);
        Assert.True(disconnectIndex > lastErrorIndex);
    }

    [Fact]
    public async Task Pass_through_frames_for_unknown_connection()
    {
        var harness = new SequencerHarness();
        var session = Session("unknown", "conn-x");
        harness.Connections.Result = false;

        await harness.Sequencer.FrameAsync(session, Call("in1"));

        Assert.Equal(new[] { CallText("in1") }, harness.Ingress.Frames.Select(f => f.Frame).ToArray());
        Assert.False(await harness.Sequencer.SendAsync(session.ChargerId, session.ConnectionId, Call("out1")));
        Assert.Equal(new[] { CallText("out1") }, harness.Connections.Sends.Select(s => s.Frame).ToArray());

        await harness.Sequencer.DisconnectAsync(session);
        Assert.Single(harness.Ingress.Disconnects);
    }

    [Fact]
    public async Task Never_put_two_calls_in_flight_per_direction_under_concurrency()
    {
        const int count = 40;
        var harness = new SequencerHarness(new OcppJSequencingOptions { InboundQueueLimit = count });
        var session = Session();
        await harness.Sequencer.ConnectAsync(session);

        var inboundIds = Channel.CreateUnbounded<string>();
        var outboundIds = Channel.CreateUnbounded<string>();
        var trackerLock = new object();
        var activeInbound = 0;
        var activeOutbound = 0;
        var maxInbound = 0;
        var maxOutbound = 0;

        void UpdateMaxLocked(int value, ref int max)
        {
            if (value > max)
            {
                max = value;
            }
        }

        harness.Ingress.OnFrameAsync = (_, frame) =>
        {
            var type = TestFrames.MessageType(frame);
            if (type == 2)
            {
                lock (trackerLock)
                {
                    activeInbound++;
                    UpdateMaxLocked(activeInbound, ref maxInbound);
                }

                inboundIds.Writer.TryWrite(TestFrames.MessageId(frame));
            }
            else if (type is 3 or 4)
            {
                lock (trackerLock)
                {
                    activeOutbound--;
                }
            }

            return Task.CompletedTask;
        };

        harness.Connections.OnSendAsync = (_, _, frame) =>
        {
            var type = TestFrames.MessageType(frame);
            if (type == 2)
            {
                lock (trackerLock)
                {
                    activeOutbound++;
                    UpdateMaxLocked(activeOutbound, ref maxOutbound);
                }

                outboundIds.Writer.TryWrite(TestFrames.MessageId(frame));
            }
            else if (type is 3 or 4)
            {
                lock (trackerLock)
                {
                    activeInbound--;
                }
            }

            return Task.FromResult(true);
        };

        var respondInbound = Task.Run(async () =>
        {
            for (var i = 0; i < count; i++)
            {
                var id = await inboundIds.Reader.ReadAsync();
                Assert.True(await harness.Sequencer.SendAsync(
                    session.ChargerId,
                    session.ConnectionId,
                    Result(id)));
            }
        });

        var respondOutbound = Task.Run(async () =>
        {
            for (var i = 0; i < count; i++)
            {
                var id = await outboundIds.Reader.ReadAsync();
                await harness.Sequencer.FrameAsync(session, Result(id));
            }
        });

        var callers = new List<Task>();
        for (var i = 0; i < count; i++)
        {
            var inboundId = $"in{i}";
            var outboundId = $"out{i}";
            callers.Add(Task.Run(() => harness.Sequencer.FrameAsync(session, Call(inboundId))));
            callers.Add(Task.Run(() => harness.Sequencer.SendAsync(
                session.ChargerId,
                session.ConnectionId,
                Call(outboundId))));
        }

        await Task.WhenAll(callers);
        await Task.WhenAll(respondInbound, respondOutbound);

        Assert.Equal(1, maxInbound);
        Assert.Equal(1, maxOutbound);
    }
}
