using Medinilla.Core.Ocpp201.Actions;
using Medinilla.Core.Ocpp201.Commands;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Ocpp201.Interfaces.Services;
using Medinilla.Core.Service.Communication;
using Medinilla.Core.Service.Sequencing;
using Medinilla.Core.Ocpp201.v1;
using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Ocpp201.DataTypes.Core;
using Medinilla.Core.Ocpp201.DataTypes.Core.Enums;
using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.WAMP;
using Medinilla.RealTime.Redis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using StackExchange.Redis;
using System.Collections.Concurrent;
using System.Text;
using System.Threading.Channels;

namespace Medinilla.Core.Service.Tests.Sequencing;

// Real Redis only. Every test returns early when MEDINILLA_REDIS_TEST_URI is unset.
[Collection("RedisReadyList")]
public class CrossReplicaRedisShould
{
    private static Harness? CreateHarness()
    {
        var redisUri = RedisTestEnvironment.RedisUri;
        if (string.IsNullOrWhiteSpace(redisUri))
        {
            return null;
        }

        var first = ConnectionMultiplexer.Connect(redisUri);
        try
        {
            var second = ConnectionMultiplexer.Connect(redisUri);
            return new Harness(first, second);
        }
        catch
        {
            first.Dispose();
            throw;
        }
    }

    private static string NewConnectionId() => Guid.NewGuid().ToString();

    private static IngressFrame Frame(
        string chargerId,
        string connectionId,
        string payload,
        long connectedAtUnixMs = 0,
        string routingKey = "reply") =>
        new(chargerId, connectionId, routingKey, connectedAtUnixMs, Encoding.UTF8.GetBytes(payload));

    private static string Call(string messageId, string action = "Reset") =>
        $"[2,\"{messageId}\",\"{action}\",{{}}]";

    private static string CallResult(string messageId) => $"[3,\"{messageId}\",{{}}]";

    private static async Task<string?> PopOwnAsync(Harness harness, CancellationToken ct = default)
    {
        var db = harness.Replicas[0].Mux.GetDatabase();

        for (var attempt = 0; attempt < 16; attempt++)
        {
            var value = await db.ListLeftPopAsync(RedisOcppKeys.ReadyQueue).WaitAsync(ct);
            if (value.IsNull)
            {
                return null;
            }

            var charger = value.ToString();
            if (harness.Owns(charger))
            {
                return charger;
            }

            // Another test may be using the same ready list. Put its entry back.
            await db.ListRightPushAsync(RedisOcppKeys.ReadyQueue, value).WaitAsync(ct);
            await Task.Delay(1, ct);
        }

        return null;
    }

    private static async Task<bool> DispatchUntilSentAsync(Harness harness, int targetSent, int timeoutMs = 15000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        var nextReplica = 0;

        while (harness.Transport.SentCount < targetSent)
        {
            if (DateTime.UtcNow > deadline)
            {
                return false;
            }

            var charger = await PopOwnAsync(harness);
            if (charger is null)
            {
                await Task.Delay(2);
                continue;
            }

            await harness.Replicas[nextReplica++ % harness.Replicas.Length]
                .Router.DispatchReadyAsync(charger);
        }

        return true;
    }

    [Fact]
    public async Task SameDirectionSequencingSendsOneCallPerReplyInSubmissionOrder()
    {
        await using var harness = CreateHarness();
        if (harness is null) return;

        var charger = harness.NewCharger();
        var connection = NewConnectionId();
        await harness.ConnectAsync(charger, connection);

        var first = harness.NewMessage("A1");
        var second = harness.NewMessage("A2");
        var third = harness.NewMessage("A3");

        await harness.Replicas[0].Router.SubmitCallAsync(charger, new OcppCallRequest(first, "Reset", "{}"));
        await harness.Replicas[1].Router.SubmitCallAsync(charger, new OcppCallRequest(second, "Reset", "{}"));
        await harness.Replicas[0].Router.SubmitCallAsync(charger, new OcppCallRequest(third, "Reset", "{}"));

        Assert.True(await DispatchUntilSentAsync(harness, 1));
        Assert.Equal([first], harness.Transport.CallMessageIds(charger));
        Assert.Equal(new ActiveCall(first, connection),
            await harness.Replicas[0].Sequencer.GetActiveAsync(CallDirection.Outbound, charger));

        await harness.Replicas[1].Router.HandleFrameAsync(Frame(charger, connection, CallResult(first)));

        Assert.True(await DispatchUntilSentAsync(harness, 2));
        Assert.Equal([first, second], harness.Transport.CallMessageIds(charger));

        await harness.Replicas[0].Router.HandleFrameAsync(Frame(charger, connection, CallResult(second)));

        Assert.True(await DispatchUntilSentAsync(harness, 3));
        Assert.Equal([first, second, third], harness.Transport.CallMessageIds(charger));

        await harness.Replicas[1].Router.HandleFrameAsync(Frame(charger, connection, CallResult(third)));

        Assert.Null(await harness.Replicas[0].Sequencer.GetActiveAsync(CallDirection.Outbound, charger));
        Assert.Equal(0, await harness.Database.ListLengthAsync(RedisOcppKeys.OutboundQueue(charger)));
    }

    [Fact]
    public async Task InboundCallIsAnsweredWhileAnOutboundCallIsOutstanding()
    {
        await using var harness = CreateHarness();
        if (harness is null) return;

        var charger = harness.NewCharger();
        var connection = NewConnectionId();
        await harness.ConnectAsync(charger, connection);

        var action = new TestAction("Heartbeat", (call, _) =>
            Task.FromResult(new RpcResult
            {
                Result = new OcppCallResult(call.MessageId, "{\"currentTime\":\"2026-01-01T00:00:00Z\"}"),
            }));
        harness.Actions.Register(action);

        var outbound = harness.NewMessage("out-1");
        var inbound = harness.NewMessage("in-1");

        await harness.Replicas[0].Router.SubmitCallAsync(charger, new OcppCallRequest(outbound, "Reset", "{}"));
        Assert.True(await DispatchUntilSentAsync(harness, 1));

        await harness.Replicas[1].Router.HandleFrameAsync(Frame(charger, connection, Call(inbound, "Heartbeat")));

        Assert.Equal(1, action.ExecuteCount);
        Assert.Contains(harness.Transport.Sent,
            s => s.Type == OcppJMessageType.CALL_RESULT && s.MessageId == inbound);

        Assert.Null(await harness.Replicas[0].Sequencer.GetActiveAsync(CallDirection.Inbound, charger));
        Assert.Equal(new ActiveCall(outbound, connection),
            await harness.Replicas[0].Sequencer.GetActiveAsync(CallDirection.Outbound, charger));
    }

    [Fact]
    public async Task ABlockedChargerDoesNotStopAnotherChargersCall()
    {
        await using var harness = CreateHarness();
        if (harness is null) return;

        var blockedCharger = harness.NewCharger();
        var otherCharger = harness.NewCharger();
        await harness.ConnectAsync(blockedCharger, NewConnectionId());
        await harness.ConnectAsync(otherCharger, NewConnectionId());

        var blockedFirst = harness.NewMessage("A1");
        var blockedSecond = harness.NewMessage("A2");
        var otherFirst = harness.NewMessage("B1");

        await harness.Replicas[0].Router.SubmitCallAsync(
            blockedCharger, new OcppCallRequest(blockedFirst, "Reset", "{}"));
        await harness.Replicas[1].Router.SubmitCallAsync(
            blockedCharger, new OcppCallRequest(blockedSecond, "Reset", "{}"));
        await harness.Replicas[0].Router.SubmitCallAsync(
            otherCharger, new OcppCallRequest(otherFirst, "Reset", "{}"));

        Assert.True(await DispatchUntilSentAsync(harness, 1));
        Assert.Equal([blockedFirst], harness.Transport.CallMessageIds(blockedCharger));

        // The blocked charger's duplicate ready entries lose the claim; B1 still goes out.
        Assert.True(await DispatchUntilSentAsync(harness, 2));

        Assert.Equal([blockedFirst], harness.Transport.CallMessageIds(blockedCharger));
        Assert.Equal([otherFirst], harness.Transport.CallMessageIds(otherCharger));
    }

    [Fact]
    public async Task AConcurrentDuplicateInboundCallIsRejectedWithGenericError()
    {
        await using var harness = CreateHarness();
        if (harness is null) return;

        var charger = harness.NewCharger();
        var connection = NewConnectionId();
        await harness.ConnectAsync(charger, connection);

        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var action = new TestAction("Heartbeat", async (call, _) =>
        {
            entered.TrySetResult(true);
            await release.Task;
            return new RpcResult { Result = new OcppCallResult(call.MessageId, "{}") };
        });
        harness.Actions.Register(action);

        var messageId = harness.NewMessage("dup");
        var frame = Frame(charger, connection, Call(messageId, "Heartbeat"));

        var first = harness.Replicas[0].Router.HandleFrameAsync(frame);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var second = harness.Replicas[1].Router.HandleFrameAsync(frame);
        await second.WaitAsync(TimeSpan.FromSeconds(5));

        release.TrySetResult(true);
        await first.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(1, action.ExecuteCount);

        var results = harness.Transport.Sent
            .Where(s => s.MessageId == messageId)
            .ToArray();

        Assert.Single(results, s => s.Type == OcppJMessageType.CALL_RESULT);
        Assert.Single(results, s =>
            s.Type == OcppJMessageType.CALL_ERROR &&
            Encoding.UTF8.GetString(s.Payload).Contains(OcppCallError.ErrorCodes.GenericError));
    }

    [Fact]
    public async Task RepliesWithTheWrongMessageOrConnectionDoNotReleaseTheActiveCall()
    {
        await using var harness = CreateHarness();
        if (harness is null) return;

        var charger = harness.NewCharger();
        var connection = NewConnectionId();
        await harness.ConnectAsync(charger, connection);

        var messageId = harness.NewMessage("out-1");
        await harness.Replicas[0].Router.SubmitCallAsync(charger, new OcppCallRequest(messageId, "Reset", "{}"));
        Assert.True(await DispatchUntilSentAsync(harness, 1));

        var command = harness.Commands.For("Reset");

        await harness.Replicas[0].Router.HandleFrameAsync(
            Frame(charger, connection, CallResult(harness.NewMessage("wrong"))));

        await harness.Replicas[1].Router.HandleFrameAsync(
            Frame(charger, NewConnectionId(), CallResult(messageId)));

        Assert.Equal(0, command.ResponseCount);
        Assert.Equal(new ActiveCall(messageId, connection),
            await harness.Replicas[0].Sequencer.GetActiveAsync(CallDirection.Outbound, charger));

        await harness.Replicas[1].Router.HandleFrameAsync(Frame(charger, connection, CallResult(messageId)));

        Assert.Equal(1, command.ResponseCount);
        Assert.Null(await harness.Replicas[0].Sequencer.GetActiveAsync(CallDirection.Outbound, charger));
    }

    [Fact]
    public async Task ReconnectClearsTheOldConnectionAndDispatchesQueuedCallsToTheNewOne()
    {
        await using var harness = CreateHarness();
        if (harness is null) return;

        var charger = harness.NewCharger();
        var oldConnection = NewConnectionId();
        var newConnection = NewConnectionId();
        await harness.ConnectAsync(charger, oldConnection);

        var first = harness.NewMessage("R1");
        var second = harness.NewMessage("R2");
        var inbound = harness.NewMessage("in-1");

        await harness.Replicas[0].Router.SubmitCallAsync(charger, new OcppCallRequest(first, "Reset", "{}"));
        await harness.Replicas[1].Router.SubmitCallAsync(charger, new OcppCallRequest(second, "Reset", "{}"));
        Assert.True(await DispatchUntilSentAsync(harness, 1));

        await harness.Replicas[0].Sequencer.TryActivateInboundAsync(
            charger, new ActiveCall(inbound, oldConnection));

        await harness.Replicas[1].Router.HandleDisconnectAsync(charger, oldConnection);

        Assert.Null(await harness.Replicas[0].Sequencer.GetActiveAsync(CallDirection.Inbound, charger));
        Assert.Null(await harness.Replicas[0].Sequencer.GetActiveAsync(CallDirection.Outbound, charger));
        Assert.Single(harness.Execution.ResultsFor(charger),
            r => r.MessageId == first && r.ErrorMessage == "Error contacting charging station");

        var unbootsAfterOldDisconnect = harness.Booting.DisconnectCount;
        Assert.Equal(1, unbootsAfterOldDisconnect);

        await harness.ConnectAsync(charger, newConnection);

        Assert.True(await DispatchUntilSentAsync(harness, 2));
        var secondSend = harness.Transport.CallFrames(charger).Single(s => s.MessageId == second);
        Assert.Equal(newConnection, secondSend.To.ConnectionId);
        Assert.Equal(new ActiveCall(second, newConnection),
            await harness.Replicas[0].Sequencer.GetActiveAsync(CallDirection.Outbound, charger));

        var settlementsBeforeStale = harness.Execution.Results.Count;

        await harness.Replicas[1].Router.HandleDisconnectAsync(charger, oldConnection);

        Assert.Equal(new ActiveCall(second, newConnection),
            await harness.Replicas[0].Sequencer.GetActiveAsync(CallDirection.Outbound, charger));
        Assert.Equal(settlementsBeforeStale, harness.Execution.Results.Count);
        Assert.Equal(unbootsAfterOldDisconnect, harness.Booting.DisconnectCount);

        await harness.Replicas[0].Router.HandleDisconnectAsync(charger, newConnection);
        Assert.Null(await harness.Replicas[0].Sequencer.GetActiveAsync(CallDirection.Outbound, charger));
        Assert.Single(harness.Execution.ResultsFor(charger),
            r => r.MessageId == second && r.ErrorMessage == "Error contacting charging station");
    }

    [Fact]
    public async Task LostWakeUpStressSendsEveryCallOnceInOrderWithOneOutstandingPerCharger()
    {
        await using var harness = CreateHarness();
        if (harness is null) return;

        const int chargerCount = 20;
        const int callsPerCharger = 10;

        var plan = new List<(string Charger, int Replica, string[] Messages)>();
        for (var chargerIndex = 0; chargerIndex < chargerCount; chargerIndex++)
        {
            var charger = harness.NewCharger();
            await harness.ConnectAsync(charger, NewConnectionId());

            var messages = Enumerable.Range(0, callsPerCharger)
                .Select(callIndex => harness.NewMessage($"S{chargerIndex}-C{callIndex}"))
                .ToArray();

            plan.Add((charger, chargerIndex % 2, messages));
        }

        var outstanding = new ConcurrentDictionary<string, string>();
        var violations = new ConcurrentQueue<string>();

        harness.Transport.OnSent = sent =>
        {
            if (sent.Type != OcppJMessageType.CALL)
            {
                return;
            }

            if (!outstanding.TryAdd(sent.ChargerId, sent.MessageId))
            {
                violations.Enqueue(
                    $"Two outstanding CALLs for {sent.ChargerId}: {sent.MessageId} while {outstanding[sent.ChargerId]} was still active.");
            }
        };

        using var cts = new CancellationTokenSource();
        var workers = Enumerable.Range(0, harness.Replicas.Length)
            .Select(replicaIndex => Task.Run(async () =>
            {
                while (!cts.IsCancellationRequested)
                {
                    try
                    {
                        var charger = await PopOwnAsync(harness, cts.Token);
                        if (charger is null)
                        {
                            await Task.Delay(1, cts.Token);
                            continue;
                        }

                        await harness.Replicas[replicaIndex].Router
                            .DispatchReadyAsync(charger, cts.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        violations.Enqueue("Worker failed: " + ex);
                        break;
                    }
                }
            }))
            .ToArray();

        var total = chargerCount * callsPerCharger;
        var responded = 0;
        var responder = Task.Run(async () =>
        {
            while (responded < total)
            {
                var sent = await harness.Transport.ReadSentAsync(cts.Token);
                if (sent.Type != OcppJMessageType.CALL)
                {
                    continue;
                }

                // A second CALL for this charger before its reply is handled is a
                // sequencing failure, so clear only when we start the reply.
                outstanding.TryRemove(sent.ChargerId, out _);

                var replica = harness.Replicas[Random.Shared.Next(harness.Replicas.Length)];
                await replica.Router.HandleFrameAsync(
                    Frame(sent.ChargerId, sent.To.ConnectionId, CallResult(sent.MessageId)),
                    cts.Token);

                responded++;
            }
        });

        try
        {
            var submitters = plan
                .Select(entry => Task.Run(async () =>
                {
                    foreach (var messageId in entry.Messages)
                    {
                        await harness.Replicas[entry.Replica].Router.SubmitCallAsync(
                            entry.Charger,
                            new OcppCallRequest(messageId, "Reset", "{}"),
                            cts.Token);
                    }
                }))
                .ToArray();

            await Task.WhenAll(submitters);

            var completed = await Task.WhenAny(responder, Task.Delay(TimeSpan.FromSeconds(30)));
            if (completed != responder)
            {
                Assert.Fail("Lost-wake-up stress did not finish within 30 seconds.");
            }

            await responder;
        }
        finally
        {
            cts.Cancel();

            try
            {
                await Task.WhenAll(workers);
            }
            catch (OperationCanceledException)
            {
            }
        }

        Assert.Empty(violations);

        foreach (var entry in plan)
        {
            Assert.Equal(entry.Messages, harness.Transport.CallMessageIds(entry.Charger));
            Assert.Equal(0, await harness.Database.ListLengthAsync(RedisOcppKeys.OutboundQueue(entry.Charger)));
            Assert.False(await harness.Database.KeyExistsAsync(
                RedisOcppKeys.ActiveKey(CallDirection.Outbound, entry.Charger)));
        }
    }

    [Fact]
    public async Task TimeoutSweepReleasesOnceAcrossReplicasAndReSignalsStrandedCalls()
    {
        await using var harness = CreateHarness();
        if (harness is null) return;

        var charger = harness.NewCharger();
        var connection = NewConnectionId();
        await harness.ConnectAsync(charger, connection);

        var timedOut = harness.NewMessage("T1");
        var queued = harness.NewMessage("T2");

        await harness.Replicas[0].Router.SubmitCallAsync(charger, new OcppCallRequest(timedOut, "Reset", "{}"));
        await harness.Replicas[1].Router.SubmitCallAsync(charger, new OcppCallRequest(queued, "Reset", "{}"));
        Assert.True(await DispatchUntilSentAsync(harness, 1));

        var activeKey = RedisOcppKeys.ActiveKey(CallDirection.Outbound, charger);
        await harness.Database.KeyExpireAsync(activeKey, TimeSpan.FromSeconds(5));
        await harness.Database.ListRemoveAsync(RedisOcppKeys.ReadyQueue, charger, 0);

        await Task.WhenAll(harness.Replicas.Select(replica => replica.Sweeper.SweepAsync()));

        Assert.Null(await harness.Replicas[0].Sequencer.GetActiveAsync(CallDirection.Outbound, charger));
        Assert.Single(harness.Execution.ResultsFor(charger),
            r => r.MessageId == timedOut && r.ErrorMessage == "Timed out");

        var ready = await harness.Database.ListRangeAsync(RedisOcppKeys.ReadyQueue);
        Assert.Contains(charger, ready.Select(value => value.ToString()));

        Assert.True(await DispatchUntilSentAsync(harness, 2));
        Assert.Equal([timedOut, queued], harness.Transport.CallMessageIds(charger));
    }

    [Fact]
    public async Task FailoverToNewConnectionSettlesOldCallImmediatelyAndDispatchesNextToNewConnection()
    {
        await using var harness = CreateHarness();
        if (harness is null) return;

        var charger = harness.NewCharger();
        var oldConnection = await harness.ConnectAsync(charger, NewConnectionId(), replica: 0);

        var first = harness.NewMessage("F1");
        var second = harness.NewMessage("F2");

        await harness.Replicas[0].Router.SubmitCallAsync(charger, new OcppCallRequest(first, "Reset", "{}"));
        Assert.Equal(charger, await PopOwnAsync(harness));
        await harness.Replicas[0].Router.DispatchReadyAsync(charger);

        Assert.Equal(new ActiveCall(first, oldConnection.ConnectionId),
            await harness.Replicas[0].Sequencer.GetActiveAsync(CallDirection.Outbound, charger));
        var firstSend = harness.Transport.CallFrames(charger).Single(s => s.MessageId == first);
        Assert.Equal(oldConnection.ConnectionId, firstSend.To.ConnectionId);
        Assert.Equal(oldConnection.RoutingKey, firstSend.To.RoutingKey);

        await harness.Replicas[0].Router.SubmitCallAsync(charger, new OcppCallRequest(second, "Reset", "{}"));

        var newConnection = await harness.ConnectAsync(charger, NewConnectionId(), replica: 1);

        Assert.Single(harness.Execution.ResultsFor(charger),
            r => r.MessageId == first && r.Error && r.ErrorMessage == "Connection replaced");
        Assert.Null(await harness.Replicas[0].Sequencer.GetActiveAsync(CallDirection.Outbound, charger));

        Assert.True(await DispatchUntilSentAsync(harness, 2));
        var secondSend = harness.Transport.CallFrames(charger).Single(s => s.MessageId == second);
        Assert.Equal(newConnection.ConnectionId, secondSend.To.ConnectionId);
        Assert.Equal(newConnection.RoutingKey, secondSend.To.RoutingKey);
        Assert.Equal(new ActiveCall(second, newConnection.ConnectionId),
            await harness.Replicas[0].Sequencer.GetActiveAsync(CallDirection.Outbound, charger));
    }

    [Fact]
    public async Task OutOfOrderConnectForOlderConnectionLeavesNewerLocation()
    {
        await using var harness = CreateHarness();
        if (harness is null) return;

        var charger = harness.NewCharger();
        var newer = await harness.ConnectAsync(charger, NewConnectionId(), replica: 1, connectedAtUnixMs: 2_000_000);
        await harness.ConnectAsync(charger, NewConnectionId(), replica: 0, connectedAtUnixMs: 1_000_000);

        Assert.Equal(newer, await harness.Replicas[0].LocationStore.GetAsync(charger));

        var queued = harness.NewMessage("OO");
        await harness.Replicas[0].Router.SubmitCallAsync(charger, new OcppCallRequest(queued, "Reset", "{}"));
        Assert.True(await DispatchUntilSentAsync(harness, 1));

        var sent = harness.Transport.CallFrames(charger).Single(s => s.MessageId == queued);
        Assert.Equal(newer.ConnectionId, sent.To.ConnectionId);
        Assert.Equal(newer.RoutingKey, sent.To.RoutingKey);
    }

    [Fact]
    public async Task FrameFromNewConnectionWithoutClientConnectMovesLocationAndDispatchesQueuedCalls()
    {
        await using var harness = CreateHarness();
        if (harness is null) return;

        var charger = harness.NewCharger();
        var oldConnection = await harness.ConnectAsync(charger, NewConnectionId(), replica: 0);

        var queued = harness.NewMessage("L1");
        await harness.Replicas[0].Router.SubmitCallAsync(charger, new OcppCallRequest(queued, "Reset", "{}"));

        var action = new TestAction("Heartbeat", (call, _) =>
            Task.FromResult(new RpcResult
            {
                Result = new OcppCallResult(call.MessageId, "{}"),
            }));
        harness.Actions.Register(action);

        var newConnectionId = NewConnectionId();
        var newConnectedAt = oldConnection.ConnectedAtUnixMs + 1000;
        var expectedLocation = new ChargerConnection(harness.RoutingKeyFor(1), newConnectionId, newConnectedAt);
        var inbound = harness.NewMessage("in-1");

        await harness.Replicas[1].Router.HandleFrameAsync(Frame(
            charger,
            newConnectionId,
            Call(inbound, "Heartbeat"),
            newConnectedAt,
            expectedLocation.RoutingKey));

        Assert.Equal(expectedLocation, await harness.Replicas[0].LocationStore.GetAsync(charger));
        Assert.Equal(1, action.ExecuteCount);
        Assert.Contains(harness.Transport.Sent,
            s => s.Type == OcppJMessageType.CALL_RESULT && s.MessageId == inbound);

        var sentAfterFrame = harness.Transport.SentCount;
        Assert.True(await DispatchUntilSentAsync(harness, sentAfterFrame + 1));
        var queuedSend = harness.Transport.CallFrames(charger).Single(s => s.MessageId == queued);
        Assert.Equal(expectedLocation.ConnectionId, queuedSend.To.ConnectionId);
        Assert.Equal(expectedLocation.RoutingKey, queuedSend.To.RoutingKey);
    }

    private sealed class Harness : IAsyncDisposable
    {
        private readonly ConnectionMultiplexer[] _muxes;
        private readonly List<string> _chargers = [];
        private readonly HashSet<string> _chargerSet = [];
        private readonly ConcurrentBag<string> _messageIds = [];

        public Harness(ConnectionMultiplexer first, ConnectionMultiplexer second)
        {
            _muxes = [first, second];

            Replicas = _muxes.Select(CreateReplica).ToArray();
            Database = first.GetDatabase();
        }

        public Replica[] Replicas { get; }
        public IDatabase Database { get; }
        public TestTransport Transport { get; } = new();
        public TestExecutionService Execution { get; } = new();
        public TestActionsFactory Actions { get; } = new();
        public TestCommandFactory Commands { get; } = new();
        public TestBootingService Booting { get; } = new();
        public TestRouterServices RouterServices { get; } = new();

        public string NewCharger()
        {
            var charger = $"cr-{Guid.NewGuid():N}";
            _chargers.Add(charger);
            _chargerSet.Add(charger);
            return charger;
        }

        public string NewMessage(string label)
        {
            var messageId = $"{label}-{Guid.NewGuid():N}";
            _messageIds.Add(messageId);
            return messageId;
        }

        public bool Owns(string chargerId) => _chargerSet.Contains(chargerId);

        private long _nextTimestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        private long NextTimestamp() => Interlocked.Increment(ref _nextTimestamp);

        public string RoutingKeyFor(int replica) => $"reply-w{replica}";

        public async Task<ChargerConnection> ConnectAsync(
            string chargerId,
            string connectionId,
            int replica = 0,
            long? connectedAtUnixMs = null)
        {
            var connection = new ChargerConnection(
                RoutingKeyFor(replica),
                connectionId,
                connectedAtUnixMs ?? NextTimestamp());
            await Replicas[replica].Router.HandleConnectAsync(chargerId, connection);
            return connection;
        }

        private Replica CreateReplica(ConnectionMultiplexer mux)
        {
            var provider = new ServiceCollection()
                .AddKeyedSingleton<ConnectionMultiplexer>(RedisUtils.ProducerConnectionMultiplexer, mux)
                .BuildServiceProvider();

            var table = new RedisRoutingTable(provider);
            var db = mux.GetDatabase();
            var server = mux.GetServer(mux.GetEndPoints()[0]);
            var sequencer = new OcppCallSequencer(
                new RedisCallStateStore(db, server),
                new RedisOutboundCallQueue(db, server, NullLogger<RedisOutboundCallQueue>.Instance));
            var locationStore = new RedisChargerLocationStore(db);

            var router = new OcppCallRouter(
                NullLogger<OcppCallRouter>.Instance,
                RouterServices,
                Booting,
                Actions,
                Commands,
                table,
                Execution,
                sequencer,
                Transport,
                locationStore);

            var sweeper = new OcppCallTimeoutSweeper(
                sequencer,
                Execution,
                table,
                NullLogger<OcppCallTimeoutSweeper>.Instance);

            return new Replica(mux, provider, sequencer, router, sweeper, locationStore);
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var charger in _chargers)
            {
                await Database.KeyDeleteAsync(RedisOcppKeys.OutboundQueue(charger));
                await Database.KeyDeleteAsync(RedisOcppKeys.ActiveKey(CallDirection.Inbound, charger));
                await Database.KeyDeleteAsync(RedisOcppKeys.ActiveKey(CallDirection.Outbound, charger));
                await Database.KeyDeleteAsync(RedisOcppKeys.Location(charger));
                await Database.ListRemoveAsync(RedisOcppKeys.ReadyQueue, charger, 0);
            }

            foreach (var messageId in _messageIds.Distinct())
            {
                await Database.KeyDeleteAsync($"routing:out:{messageId}");
            }

            foreach (var replica in Replicas)
            {
                replica.Provider.Dispose();
            }

            foreach (var mux in _muxes)
            {
                mux.Dispose();
            }
        }
    }

    private sealed record Replica(
        ConnectionMultiplexer Mux,
        ServiceProvider Provider,
        OcppCallSequencer Sequencer,
        OcppCallRouter Router,
        OcppCallTimeoutSweeper Sweeper,
        RedisChargerLocationStore LocationStore);

    private sealed record SentFrame(
        string ChargerId,
        ChargerConnection To,
        OcppJMessageType Type,
        string MessageId,
        byte[] Payload);

    private sealed class TestTransport : IChargerTransport
    {
        private readonly ConcurrentQueue<SentFrame> _sent = new();
        private readonly Channel<SentFrame> _signals = Channel.CreateUnbounded<SentFrame>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });

        private int _sentCount;

        public int SentCount => Volatile.Read(ref _sentCount);

        public IReadOnlyList<SentFrame> Sent => _sent.ToArray();

        public Action<SentFrame>? OnSent { get; set; }

        public Task SendAsync(
            string chargerId,
            ChargerConnection to,
            byte[] ocppFrame,
            CancellationToken ct = default)
        {
            var parser = new OcppMessageParser();
            parser.LoadRaw(Encoding.UTF8.GetString(ocppFrame));

            var sent = new SentFrame(
                chargerId,
                to,
                parser.GetMessageType(),
                parser.TryExtractMessageId() ?? string.Empty,
                ocppFrame);

            _sent.Enqueue(sent);
            Interlocked.Increment(ref _sentCount);

            OnSent?.Invoke(sent);
            _signals.Writer.TryWrite(sent);

            return Task.CompletedTask;
        }

        public ValueTask<SentFrame> ReadSentAsync(CancellationToken ct) =>
            _signals.Reader.ReadAsync(ct);

        public List<string> CallMessageIds(string chargerId) =>
            CallFrames(chargerId).Select(frame => frame.MessageId).ToList();

        public List<SentFrame> CallFrames(string chargerId) =>
            Sent.Where(frame =>
                frame.ChargerId == chargerId && frame.Type == OcppJMessageType.CALL).ToList();
    }

    private sealed class TestAction(
        string actionName,
        Func<OcppCallRequest, string, Task<RpcResult>> execute) : IOcppAction
    {
        private int _executeCount;

        public string ActionName { get; } = actionName;

        public int ExecuteCount => Volatile.Read(ref _executeCount);

        public Task<RpcResult> Execute(OcppCallRequest call, string clientIdentifier)
        {
            Interlocked.Increment(ref _executeCount);
            return execute(call, clientIdentifier);
        }
    }

    private sealed class TestActionsFactory : IOcppActionsFactory
    {
        private readonly ConcurrentDictionary<string, IOcppAction> _actions = new();

        public void Register(IOcppAction action) => _actions[action.ActionName] = action;

        public IOcppAction? GetAction(string actionName) =>
            _actions.TryGetValue(actionName, out var action) ? action : null;
    }

    private sealed class TestCommandFactory : IOcppChargerCommandFactory
    {
        private readonly ConcurrentDictionary<string, RecordingCommand> _commands = new();

        public RecordingCommand For(string action) =>
            _commands.GetOrAdd(action, name => new RecordingCommand(name));

        public IOcppChargerCommand? GetCommand(string action) => For(action);
    }

    private sealed class RecordingCommand(string action) : IOcppChargerCommand
    {
        private int _responseCount;
        private int _errorCount;

        public string Action { get; } = action;
        public int ResponseCount => Volatile.Read(ref _responseCount);
        public int ErrorCount => Volatile.Read(ref _errorCount);

        public Task HandleResponse(
            string clientIdentifier,
            OcppCallResult result,
            ICommandExecutionService executionService)
        {
            Interlocked.Increment(ref _responseCount);
            return Task.CompletedTask;
        }

        public Task HandleError(
            string clientIdentifier,
            OcppCallError error,
            ICommandExecutionService executionService)
        {
            Interlocked.Increment(ref _errorCount);
            return Task.CompletedTask;
        }
    }

    private sealed class TestExecutionService : ICommandExecutionService
    {
        private readonly ConcurrentQueue<(string ClientId, ExecutionResult Result)> _results = new();

        public IReadOnlyList<ExecutionResult> Results =>
            _results.Select(entry => entry.Result).ToArray();

        public IReadOnlyList<ExecutionResult> ResultsFor(string clientId) =>
            _results.Where(entry => entry.ClientId == clientId)
                .Select(entry => entry.Result)
                .ToArray();

        public Task RegisterExecution(string clientIdentifier, string messageId, string actionName) =>
            Task.CompletedTask;

        public Task SetExecutionResult(string clientIdentifier, ExecutionResult result)
        {
            _results.Enqueue((clientIdentifier, result));
            return Task.CompletedTask;
        }

        public Task<IEnumerable<ExecutionResult>> FetchExecutionsForCharger(string clientIdentifier) =>
            Task.FromResult(ResultsFor(clientIdentifier).AsEnumerable());
    }

    private sealed class TestBootingService : IChargingStationBootingService
    {
        private int _disconnectCount;

        public int DisconnectCount => Volatile.Read(ref _disconnectCount);

        public Task<BootupResult> ProcessBootup(
            string clientIdentifier,
            BootNotificationRequest request) =>
            throw new NotSupportedException();

        public Task DisconnectClient(string clientIdentifier)
        {
            Interlocked.Increment(ref _disconnectCount);
            return Task.CompletedTask;
        }
    }

    private sealed class TestRouterServices : IRouterServices
    {
        public Task<bool> ValidateChargingStationAvailability(string clientIdentifier) =>
            Task.FromResult(true);
    }
}
