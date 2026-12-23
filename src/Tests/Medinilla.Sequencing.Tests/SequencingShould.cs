using Medinilla.Core.Abstractions.Transport;
using System.Text;
using System.Threading.Channels;

namespace Medinilla.Sequencing.Tests;

public class SequencingShould
{
    private static OcppJMessageQueue CreateQueue(
        OcppJSequencingOptions? options = null,
        FakeTimeProvider? time = null)
        => new(options ?? new OcppJSequencingOptions(), time ?? new FakeTimeProvider());

    private static void AssertNone(OcppQueueActions actions)
    {
        Assert.Empty(actions.ToCore);
        Assert.Empty(actions.ToCharger);
    }

    private static void AssertFrames(OcppQueueActions actions, string[] toCore, string[] toCharger)
    {
        Assert.Equal(toCore, actions.ToCore.Select(TestFrames.Text).ToArray());
        Assert.Equal(toCharger, actions.ToCharger.Select(TestFrames.Text).ToArray());
    }

    [Fact]
    public void Hold_inbound_calls_until_core_reply_then_hand_over_in_order()
    {
        var queue = CreateQueue(new OcppJSequencingOptions { InboundQueueLimit = 2 });

        AssertFrames(
            queue.FromCharger(TestFrames.Call("in1")),
            [TestFrames.Text(TestFrames.Call("in1"))],
            []);
        AssertNone(queue.FromCharger(TestFrames.Call("in2")));
        AssertNone(queue.FromCharger(TestFrames.Call("in3")));

        AssertFrames(
            queue.FromCore(TestFrames.Result("in1")),
            [TestFrames.Text(TestFrames.Call("in2"))],
            [TestFrames.Text(TestFrames.Result("in1"))]);

        AssertFrames(
            queue.FromCore(TestFrames.Error("in2")),
            [TestFrames.Text(TestFrames.Call("in3"))],
            [TestFrames.Text(TestFrames.Error("in2"))]);

        AssertFrames(
            queue.FromCore(TestFrames.Result("in3")),
            [],
            [TestFrames.Text(TestFrames.Result("in3"))]);
    }

    [Fact]
    public void Return_generic_error_when_inbound_queue_is_full()
    {
        var queue = CreateQueue(new OcppJSequencingOptions { InboundQueueLimit = 2 });

        queue.FromCharger(TestFrames.Call("in1"));
        queue.FromCharger(TestFrames.Call("in2"));
        queue.FromCharger(TestFrames.Call("in3"));

        var actions = queue.FromCharger(TestFrames.Call("in4"));

        Assert.Empty(actions.ToCore);
        Assert.Equal(
            new[] { TestFrames.ExpectedError("in4", "Inbound queue full.") },
            actions.ToCharger.Select(TestFrames.Text).ToArray());
    }

    [Fact]
    public void Hold_outbound_calls_until_charger_reply_then_hand_over_in_order()
    {
        var queue = CreateQueue();

        AssertFrames(
            queue.FromCore(TestFrames.Call("out1")),
            [],
            [TestFrames.Text(TestFrames.Call("out1"))]);
        AssertNone(queue.FromCore(TestFrames.Call("out2")));
        AssertNone(queue.FromCore(TestFrames.Call("out3")));
        AssertNone(queue.FromCore(TestFrames.Call("out4")));

        AssertFrames(
            queue.FromCharger(TestFrames.Result("out1")),
            [TestFrames.Text(TestFrames.Result("out1"))],
            [TestFrames.Text(TestFrames.Call("out2"))]);

        AssertFrames(
            queue.FromCharger(TestFrames.Error("out2")),
            [TestFrames.Text(TestFrames.Error("out2"))],
            [TestFrames.Text(TestFrames.Call("out3"))]);

        AssertFrames(
            queue.FromCharger(TestFrames.Result("out3")),
            [TestFrames.Text(TestFrames.Result("out3"))],
            [TestFrames.Text(TestFrames.Call("out4"))]);

        AssertFrames(
            queue.FromCharger(TestFrames.Result("out4")),
            [TestFrames.Text(TestFrames.Result("out4"))],
            []);
    }

    [Fact]
    public void Drop_unmatched_replies_in_both_directions_without_freeing_the_lane()
    {
        var queue = CreateQueue();

        queue.FromCore(TestFrames.Call("out1"));
        queue.FromCharger(TestFrames.Call("in1"));

        AssertNone(queue.FromCharger(TestFrames.Result("wrong-out")));
        AssertFrames(
            queue.FromCharger(TestFrames.Result("out1")),
            [TestFrames.Text(TestFrames.Result("out1"))],
            []);

        AssertNone(queue.FromCore(TestFrames.Error("wrong-in")));
        AssertFrames(
            queue.FromCore(TestFrames.Result("in1")),
            [],
            [TestFrames.Text(TestFrames.Result("in1"))]);
    }

    [Fact]
    public void Keep_inbound_and_outbound_lanes_independent()
    {
        var queue = CreateQueue();

        AssertFrames(
            queue.FromCore(TestFrames.Call("out1")),
            [],
            [TestFrames.Text(TestFrames.Call("out1"))]);
        AssertFrames(
            queue.FromCharger(TestFrames.Call("in1")),
            [TestFrames.Text(TestFrames.Call("in1"))],
            []);

        AssertFrames(
            queue.FromCore(TestFrames.Result("in1")),
            [],
            [TestFrames.Text(TestFrames.Result("in1"))]);
        AssertFrames(
            queue.FromCharger(TestFrames.Result("out1")),
            [TestFrames.Text(TestFrames.Result("out1"))],
            []);
    }

    [Fact]
    public void Timeout_inbound_call_after_timeout_and_hand_over_to_next_buffered_call()
    {
        var time = new FakeTimeProvider();
        var options = new OcppJSequencingOptions
        {
            CallTimeout = TimeSpan.FromSeconds(90),
            SweepInterval = TimeSpan.FromSeconds(5),
        };
        var queue = CreateQueue(options, time);

        queue.FromCharger(TestFrames.Call("in1"));
        queue.FromCharger(TestFrames.Call("in2"));

        time.Advance(options.CallTimeout - TimeSpan.FromSeconds(1));
        AssertNone(queue.Sweep());

        time.Advance(TimeSpan.FromSeconds(1));
        AssertFrames(
            queue.Sweep(),
            [TestFrames.Text(TestFrames.Call("in2"))],
            []);

        time.Advance(options.CallTimeout - TimeSpan.FromSeconds(1));
        AssertNone(queue.Sweep());

        time.Advance(TimeSpan.FromSeconds(1));
        AssertFrames(queue.Sweep(), [], []);
    }

    [Fact]
    public void Timeout_outbound_call_emits_timed_out_error_to_core_and_sends_next()
    {
        var time = new FakeTimeProvider();
        var options = new OcppJSequencingOptions { CallTimeout = TimeSpan.FromSeconds(90) };
        var queue = CreateQueue(options, time);

        queue.FromCore(TestFrames.Call("out1"));
        queue.FromCore(TestFrames.Call("out2"));

        time.Advance(options.CallTimeout - TimeSpan.FromSeconds(1));
        AssertNone(queue.Sweep());

        time.Advance(TimeSpan.FromSeconds(1));
        AssertFrames(
            queue.Sweep(),
            [TestFrames.ExpectedError("out1", "Timed out")],
            [TestFrames.Text(TestFrames.Call("out2"))]);

        time.Advance(options.CallTimeout - TimeSpan.FromSeconds(1));
        AssertNone(queue.Sweep());

        time.Advance(TimeSpan.FromSeconds(1));
        AssertFrames(
            queue.Sweep(),
            [TestFrames.ExpectedError("out2", "Timed out")],
            []);
    }

    [Fact]
    public void Close_errors_outbound_in_flight_and_buffered_calls_then_ignores_later_calls()
    {
        var queue = CreateQueue();

        queue.FromCore(TestFrames.Call("out1"));
        queue.FromCore(TestFrames.Call("out2"));
        queue.FromCore(TestFrames.Call("out3"));
        queue.FromCharger(TestFrames.Call("in1"));
        queue.FromCharger(TestFrames.Call("in2"));

        var actions = queue.Close();

        Assert.Empty(actions.ToCharger);
        Assert.Equal(
            new[]
            {
                TestFrames.ExpectedError("out1", "Error contacting charging station"),
                TestFrames.ExpectedError("out2", "Error contacting charging station"),
                TestFrames.ExpectedError("out3", "Error contacting charging station"),
            },
            actions.ToCore.Select(TestFrames.Text).ToArray());

        AssertNone(queue.FromCharger(TestFrames.Call("in3")));
        AssertNone(queue.FromCore(TestFrames.Call("out4")));
        AssertNone(queue.FromCharger(Encoding.UTF8.GetBytes("not-a-frame")));
        AssertNone(queue.Sweep());
        AssertNone(queue.Close());
    }

    [Fact]
    public void Pass_through_unreadable_frames_in_their_direction()
    {
        var queue = CreateQueue();
        var badForCore = Encoding.UTF8.GetBytes("not-a-frame");
        var badForCharger = Encoding.UTF8.GetBytes("[1,\"id\"]");

        var fromCharger = queue.FromCharger(badForCore);
        Assert.Equal(badForCore, Assert.Single(fromCharger.ToCore));
        Assert.Empty(fromCharger.ToCharger);

        var fromCore = queue.FromCore(badForCharger);
        Assert.Empty(fromCore.ToCore);
        Assert.Equal(badForCharger, Assert.Single(fromCore.ToCharger));
    }

    [Fact]
    public async Task Never_put_two_calls_in_flight_per_lane_under_concurrency()
    {
        const int count = 40;
        var queue = CreateQueue(new OcppJSequencingOptions { InboundQueueLimit = count });
        var inboundForwards = Channel.CreateUnbounded<string>();
        var outboundForwards = Channel.CreateUnbounded<string>();
        var tracker = new object();
        var activeInbound = 0;
        var activeOutbound = 0;
        var maxInbound = 0;
        var maxOutbound = 0;
        var forwardedInbound = 0;
        var forwardedOutbound = 0;

        void Track(OcppQueueActions actions)
        {
            lock (tracker)
            {
                foreach (var frame in actions.ToCore)
                {
                    if (TestFrames.MessageType(frame) is 3 or 4)
                    {
                        activeOutbound--;
                    }
                }

                foreach (var frame in actions.ToCharger)
                {
                    if (TestFrames.MessageType(frame) is 3 or 4)
                    {
                        activeInbound--;
                    }
                }

                foreach (var frame in actions.ToCore)
                {
                    if (TestFrames.MessageType(frame) == 2)
                    {
                        activeInbound++;
                        maxInbound = Math.Max(maxInbound, activeInbound);
                        forwardedInbound++;
                        inboundForwards.Writer.TryWrite(TestFrames.MessageId(frame));
                    }
                }

                foreach (var frame in actions.ToCharger)
                {
                    if (TestFrames.MessageType(frame) == 2)
                    {
                        activeOutbound++;
                        maxOutbound = Math.Max(maxOutbound, activeOutbound);
                        forwardedOutbound++;
                        outboundForwards.Writer.TryWrite(TestFrames.MessageId(frame));
                    }
                }
            }
        }

        var respondInbound = Task.Run(async () =>
        {
            for (var i = 0; i < count; i++)
            {
                var id = await inboundForwards.Reader.ReadAsync();
                Track(queue.FromCore(TestFrames.Result(id)));
            }
        });

        var respondOutbound = Task.Run(async () =>
        {
            for (var i = 0; i < count; i++)
            {
                var id = await outboundForwards.Reader.ReadAsync();
                Track(queue.FromCharger(TestFrames.Result(id)));
            }
        });

        var callers = new List<Task>();
        for (var i = 0; i < count; i++)
        {
            var inboundId = $"in{i}";
            var outboundId = $"out{i}";
            callers.Add(Task.Run(() => Track(queue.FromCharger(TestFrames.Call(inboundId)))));
            callers.Add(Task.Run(() => Track(queue.FromCore(TestFrames.Call(outboundId)))));
        }

        await Task.WhenAll(callers);
        await Task.WhenAll(respondInbound, respondOutbound);

        Assert.Equal(count, forwardedInbound);
        Assert.Equal(count, forwardedOutbound);
        Assert.Equal(1, maxInbound);
        Assert.Equal(1, maxOutbound);
        Assert.Equal(0, activeInbound);
        Assert.Equal(0, activeOutbound);
    }
}
