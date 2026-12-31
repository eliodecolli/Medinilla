using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Abstractions.Transport;
using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.Services;
using Medinilla.Core.Routing;
using Medinilla.Transport.Redis.Messaging;
using Medinilla.Sequencing;
using Medinilla.Transport.Redis;
using Medinilla.Transport.Redis.Comms;
using Medinilla.Transport.Redis.Core;
using Medinilla.Transport.Redis.Gateway;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using StackExchange.Redis;
using System.Collections.Concurrent;
using System.Text;

namespace Medinilla.Services.Tests.Integration;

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
            return new Harness(first, second, redisUri);
        }
        catch
        {
            first.Dispose();
            throw;
        }
    }

    private static string NewConnectionId() => Guid.NewGuid().ToString();

    private static string Call(string messageId, string action = "Reset") =>
        $"[2,\"{messageId}\",\"{action}\",{{}}]";

    private static string CallResult(string messageId) => $"[3,\"{messageId}\",{{}}]";

    private static OcppMessageParser ParseFrame(byte[] frame)
    {
        var parser = new OcppMessageParser();
        parser.LoadRaw(Encoding.UTF8.GetString(frame));
        return parser;
    }

    [Theory]
    [InlineData(OcppProtocols.Ocpp201)]
    [InlineData(OcppProtocols.Ocpp16)]
    public async Task GatewayConnectRegistersTheRouteForBothCoreReplicas(string protocol)
    {
        await using var harness = CreateHarness();
        if (harness is null) return;

        var routingKey = harness.NewRoutingKey("gw");
        var socket = new RecordingConnections();
        await using var gateway = harness.CreateGatewayProvider(routingKey, socket, sequencing: false);

        using var scope = gateway.CreateAsyncScope();
        var ingress = scope.ServiceProvider.GetRequiredService<IChargerIngress>();

        var charger = harness.NewCharger();
        var connectionId = NewConnectionId();
        var session = new ChargerSession(charger, connectionId, protocol);

        await ingress.ConnectAsync(session);

        Assert.Equal(0, await harness.Database.ListLengthAsync(harness.WorkQueue));

        var expected = new ChargerRoute(routingKey, connectionId, protocol);
        Assert.Equal(expected, await harness.Replicas[0].RouteTable.GetAsync(charger));
        Assert.Equal(expected, await harness.Replicas[1].RouteTable.GetAsync(charger));
    }

    [Theory]
    [InlineData(OcppProtocols.Ocpp201)]
    [InlineData(OcppProtocols.Ocpp16)]
    public async Task InboundFrameFromAnyReplicaIsDeliveredToTheOwningGateway(string protocol)
    {
        await using var harness = CreateHarness();
        if (harness is null) return;

        var ownerKey = harness.NewRoutingKey("owner");
        var otherKey = harness.NewRoutingKey("other");
        var socket = new RecordingConnections();
        await using var gateway = harness.CreateGatewayProvider(ownerKey, socket, sequencing: false);

        using var scope = gateway.CreateAsyncScope();
        var ingress = scope.ServiceProvider.GetRequiredService<IChargerIngress>();
        var reader = scope.ServiceProvider.GetRequiredService<RedisDeliveryReader>();

        var action = new TestAction("Heartbeat", (call, _) =>
            Task.FromResult(new RpcResult
            {
                Result = new OcppCallResult(call.MessageId, "{}"),
            }));
        harness.Actions.Register(action);

        var charger = harness.NewCharger();
        var connectionId = NewConnectionId();
        var session = new ChargerSession(charger, connectionId, protocol);

        await ingress.ConnectAsync(session);

        var inbound = harness.NewMessage("in-1");
        await ingress.FrameAsync(session, Encoding.UTF8.GetBytes(Call(inbound, "Heartbeat")));
        Assert.True(await harness.PopAndDispatchAsync(replicaIndex: 1));

        Assert.Equal(1, action.ExecuteCount);
        Assert.Equal(0, await harness.Database.ListLengthAsync(otherKey));

        Assert.True(await reader.ReadOnceAsync(CancellationToken.None));

        var delivered = Assert.Single(socket.Sent);
        Assert.Equal(charger, delivered.ChargerId);
        Assert.Equal(connectionId, delivered.ConnectionId);
        var parser = ParseFrame(delivered.Frame);
        Assert.Equal(OcppJMessageType.CALL_RESULT, parser.GetMessageType());
        Assert.Equal(inbound, parser.TryExtractMessageId());
        Assert.Equal(0, await harness.Database.ListLengthAsync(ownerKey));
    }

    [Fact]
    public async Task NewerRegistrationSupersedesThePreviousRoute()
    {
        await using var harness = CreateHarness();
        if (harness is null) return;

        var charger = harness.NewCharger();
        await harness.ConnectAsync(charger, NewConnectionId(), replica: 1);
        var newer = await harness.ConnectAsync(charger, NewConnectionId(), replica: 0);

        Assert.Equal(newer, await harness.Replicas[0].RouteTable.GetAsync(charger));
        Assert.Equal(newer, await harness.Replicas[1].RouteTable.GetAsync(charger));

        var messageId = harness.NewMessage("OO");
        await harness.Replicas[0].Router.SubmitCallAsync(charger, new OcppCallRequest(messageId, "Reset", "{}"));

        var response = await harness.PopResponseAsync(newer.RoutingKey);
        Assert.Equal(charger, response.ClientIdentifier);
        Assert.Equal(newer.ConnectionId, response.Payload.ConnectionIdentifier);
        var parser = ParseFrame(response.Payload.Payload.ToByteArray());
        Assert.Equal(OcppJMessageType.CALL, parser.GetMessageType());
        Assert.Equal(messageId, parser.TryExtractMessageId());
    }

    [Fact]
    public async Task FrameDoesNotChangeTheRegisteredRoute()
    {
        await using var harness = CreateHarness();
        if (harness is null) return;

        var charger = harness.NewCharger();
        var registered = await harness.ConnectAsync(charger, NewConnectionId(), replica: 0);

        var action = new TestAction("Heartbeat", (call, _) =>
            Task.FromResult(new RpcResult
            {
                Result = new OcppCallResult(call.MessageId, "{}"),
            }));
        harness.Actions.Register(action);

        var frameConnectionId = NewConnectionId();
        var frameRoutingKey = harness.NewRoutingKey("frame");
        var inbound = harness.NewMessage("in-1");

        await harness.Replicas[1].Router.HandleFrameAsync(new IngressFrame(
            charger,
            frameConnectionId,
            frameRoutingKey,
            Encoding.UTF8.GetBytes(Call(inbound, "Heartbeat"))));

        Assert.Equal(registered, await harness.Replicas[0].RouteTable.GetAsync(charger));
        Assert.Equal(registered, await harness.Replicas[1].RouteTable.GetAsync(charger));
        Assert.Equal(1, action.ExecuteCount);

        var reply = await harness.PopResponseAsync(registered.RoutingKey);
        Assert.Equal(registered.ConnectionId, reply.Payload.ConnectionIdentifier);
        var replyParser = ParseFrame(reply.Payload.Payload.ToByteArray());
        Assert.Equal(OcppJMessageType.CALL_RESULT, replyParser.GetMessageType());
        Assert.Equal(inbound, replyParser.TryExtractMessageId());
        Assert.Equal(0, await harness.Database.ListLengthAsync(frameRoutingKey));

        var queued = harness.NewMessage("L1");
        await harness.Replicas[0].Router.SubmitCallAsync(charger, new OcppCallRequest(queued, "Reset", "{}"));

        var outbound = await harness.PopResponseAsync(registered.RoutingKey);
        Assert.Equal(registered.ConnectionId, outbound.Payload.ConnectionIdentifier);
        var outboundParser = ParseFrame(outbound.Payload.Payload.ToByteArray());
        Assert.Equal(OcppJMessageType.CALL, outboundParser.GetMessageType());
        Assert.Equal(queued, outboundParser.TryExtractMessageId());
    }

    [Theory]
    [InlineData(OcppProtocols.Ocpp201)]
    [InlineData(OcppProtocols.Ocpp16)]
    public async Task TwoOutboundSubmitsAreWrittenToTheSocketOneAtATimeInSubmitOrder(string protocol)
    {
        await using var harness = CreateHarness();
        if (harness is null) return;

        var routingKey = harness.NewRoutingKey("seq");
        var socket = new RecordingConnections();
        await using var gateway = harness.CreateGatewayProvider(routingKey, socket, sequencing: true);

        using var scope = gateway.CreateAsyncScope();
        var ingress = scope.ServiceProvider.GetRequiredService<IChargerIngress>();
        var reader = scope.ServiceProvider.GetRequiredService<RedisDeliveryReader>();
        var connections = Assert.IsType<QueueingConnections>(
            scope.ServiceProvider.GetRequiredService<IChargerConnections>());
        var queue = connections.Queue;

        Assert.Equal(
            "Medinilla.Sequencing.OcppJMessageQueue",
            queue.GetType().FullName);

        var charger = harness.NewCharger();
        var connectionId = NewConnectionId();
        var session = new ChargerSession(charger, connectionId, protocol);

        await ingress.ConnectAsync(session);

        var first = harness.NewMessage("A1");
        var second = harness.NewMessage("A2");

        await harness.Replicas[0].RouterFor(protocol).SubmitCallAsync(charger, new OcppCallRequest(first, "Reset", "{}"));
        await harness.Replicas[1].RouterFor(protocol).SubmitCallAsync(charger, new OcppCallRequest(second, "Reset", "{}"));

        Assert.Equal(2, await harness.Database.ListLengthAsync(routingKey));

        Assert.True(await reader.ReadOnceAsync(CancellationToken.None));
        Assert.True(await reader.ReadOnceAsync(CancellationToken.None));

        Assert.Equal(0, await harness.Database.ListLengthAsync(routingKey));
        var firstWrite = Assert.Single(socket.Sent);
        Assert.Equal(first, ParseFrame(firstWrite.Frame).TryExtractMessageId());
        Assert.Equal(connectionId, firstWrite.ConnectionId);

        var actions = queue.FromCharger(Encoding.UTF8.GetBytes(CallResult(first)));
        foreach (var frame in actions.ToCore)
        {
            await ingress.FrameAsync(session, frame);
        }

        foreach (var frame in actions.ToCharger)
        {
            await socket.SendAsync(charger, connectionId, frame);
        }

        var writes = socket.Sent;
        Assert.Equal(2, writes.Count);
        Assert.Equal([first, second], writes.Select(w => ParseFrame(w.Frame).TryExtractMessageId()!).ToArray());
        Assert.All(writes, w => Assert.Equal(connectionId, w.ConnectionId));
        Assert.All(writes, w => Assert.Equal(OcppJMessageType.CALL, ParseFrame(w.Frame).GetMessageType()));
    }

    private sealed class Harness : IAsyncDisposable
    {
        private readonly ConnectionMultiplexer[] _muxes;
        private readonly List<string> _chargers = [];
        private readonly ConcurrentBag<string> _messageIds = [];
        private readonly ConcurrentBag<string> _routingKeys = [];

        public Harness(ConnectionMultiplexer first, ConnectionMultiplexer second, string redisUri)
        {
            RedisUri = redisUri;
            WorkQueue = $"medinilla.core.request.test.{Guid.NewGuid():N}";
            _muxes = [first, second];

            Replicas = _muxes.Select(CreateReplica).ToArray();
            Database = first.GetDatabase();
        }

        public string RedisUri { get; }
        public string WorkQueue { get; }
        public CoreReplica[] Replicas { get; }
        public IDatabase Database { get; }
        public TestActionsFactory Actions { get; } = new();
        public TestCommandFactory Commands { get; } = new();
        public TestExecutionService Execution { get; } = new();
        public TestRouterServices RouterServices { get; } = new();

        public string NewCharger()
        {
            var charger = $"cr-{Guid.NewGuid():N}";
            _chargers.Add(charger);
            return charger;
        }

        public string NewMessage(string label)
        {
            var messageId = $"{label}-{Guid.NewGuid():N}";
            _messageIds.Add(messageId);
            return messageId;
        }

        public string NewRoutingKey(string label)
        {
            var key = $"{label}-{Guid.NewGuid():N}";
            _routingKeys.Add(key);
            return key;
        }

        public async Task<ChargerRoute> ConnectAsync(
            string chargerId,
            string connectionId,
            int replica = 0,
            string? routingKey = null,
            string protocol = OcppProtocols.Ocpp201)
        {
            var route = new ChargerRoute(routingKey ?? NewRoutingKey("reply"), connectionId, protocol);
            await Replicas[replica].RouteTable.RegisterAsync(chargerId, route);
            return route;
        }

        public async Task<bool> PopAndDispatchAsync(int replicaIndex)
        {
            var value = await Database.ListLeftPopAsync(WorkQueue);
            if (value.IsNull)
            {
                return false;
            }

            await Replicas[replicaIndex % Replicas.Length].Dispatcher
                .DispatchAsync(QueuedMessageRequest.Parser.ParseFrom((byte[])value!));
            return true;
        }

        public async Task<QueuedMessageResponse> PopResponseAsync(string routingKey)
        {
            var raw = await Database.ListLeftPopAsync(routingKey);
            Assert.False(raw.IsNull, $"Expected a response queued on {routingKey}.");
            return QueuedMessageResponse.Parser.ParseFrom((byte[])raw!);
        }

        public ServiceProvider CreateGatewayProvider(
            string routingKey,
            IChargerConnections connections,
            bool sequencing)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddRedisTransport(o =>
            {
                o.Uri = RedisUri;
                o.WorkQueue = WorkQueue;
            }).ForGateway();
            services.AddSingleton<IInstanceIdentifier>(new FixedInstanceIdentifier(routingKey));

            if (sequencing)
            {
                services.AddOcppJSequencing();
                services.AddSingleton<IChargerConnections>(sp =>
                    new QueueingConnections(sp.GetRequiredService<IOcppMessageQueue>(), connections));
            }
            else
            {
                services.AddSingleton(connections);
            }

            return services.BuildServiceProvider();
        }

        private CoreReplica CreateReplica(ConnectionMultiplexer mux)
        {
            var provider = new ServiceCollection()
                .AddKeyedSingleton<ConnectionMultiplexer>(RedisUtils.ProducerConnectionMultiplexer, mux)
                .BuildServiceProvider();

            var db = mux.GetDatabase();
            var table = new RedisRoutingTable(provider);
            var routeTable = new RedisChargerRouteTable(db);
            var transport = new ChargerTransport(new RedisSender(mux));

            var routers = new Dictionary<string, OcppCallRouter>(StringComparer.Ordinal)
            {
                [OcppProtocols.Ocpp201] = CreateRouter(
                    OcppProtocols.Ocpp201,
                    "FormatViolation",
                    "OccurrenceConstraintViolation",
                    replyToUnknownMessageType: true,
                    table,
                    routeTable,
                    transport),
                [OcppProtocols.Ocpp16] = CreateRouter(
                    OcppProtocols.Ocpp16,
                    "FormationViolation",
                    "OccurenceConstraintViolation",
                    replyToUnknownMessageType: false,
                    table,
                    routeTable,
                    transport),
            };

            var dispatcherServices = new ServiceCollection();
            dispatcherServices.AddLogging();
            foreach (var (protocol, router) in routers)
            {
                dispatcherServices.AddKeyedSingleton<IOcppCallRouter>(protocol, (_, _) => router);
            }
            dispatcherServices.AddScoped<OcppCommsHandler>();

            var dispatcherProvider = dispatcherServices.BuildServiceProvider();
            var dispatcher = new CoreMessageDispatcher(
                dispatcherProvider,
                NullLogger<CoreMessageDispatcher>.Instance);

            return new CoreReplica(
                provider,
                dispatcherProvider,
                routeTable,
                routers,
                dispatcher);
        }

        private OcppCallRouter CreateRouter(
            string protocol,
            string formatViolation,
            string occurrenceConstraintViolation,
            bool replyToUnknownMessageType,
            BaseOcppRoutingTable table,
            RedisChargerRouteTable routeTable,
            ChargerTransport transport) =>
            new(
                NullLogger<OcppCallRouter>.Instance,
                new OcppProtocolProfile(
                    protocol,
                    new TestErrorVocabulary(formatViolation, occurrenceConstraintViolation),
                    replyToUnknownMessageType),
                RouterServices,
                Actions,
                Commands,
                table,
                Execution,
                transport,
                routeTable);

        public async ValueTask DisposeAsync()
        {
            await Database.KeyDeleteAsync(WorkQueue);

            foreach (var charger in _chargers)
            {
                await Database.KeyDeleteAsync(RedisOcppKeys.Route(charger));
            }

            foreach (var messageId in _messageIds.Distinct())
            {
                await Database.KeyDeleteAsync($"routing:out:{messageId}");
            }

            foreach (var routingKey in _routingKeys.Distinct())
            {
                await Database.KeyDeleteAsync(routingKey);
            }

            foreach (var replica in Replicas)
            {
                replica.DispatcherProvider.Dispose();
                replica.Provider.Dispose();
            }

            foreach (var mux in _muxes)
            {
                mux.Dispose();
            }
        }
    }

    private sealed record CoreReplica(
        ServiceProvider Provider,
        ServiceProvider DispatcherProvider,
        RedisChargerRouteTable RouteTable,
        IReadOnlyDictionary<string, OcppCallRouter> Routers,
        CoreMessageDispatcher Dispatcher)
    {
        public OcppCallRouter Router => RouterFor(OcppProtocols.Ocpp201);

        public OcppCallRouter RouterFor(string protocol) => Routers[protocol];
    }

    private sealed class FixedInstanceIdentifier(string routingKey) : IInstanceIdentifier
    {
        public string InstanceId { get; } = routingKey;
        public string RoutingKey { get; } = routingKey;
    }

    private sealed record SentConnection(string ChargerId, string ConnectionId, byte[] Frame);

    private sealed class QueueingConnections(IOcppMessageQueue queue, IChargerConnections sink) : IChargerConnections
    {
        public IOcppMessageQueue Queue { get; } = queue;

        public async Task<bool> SendAsync(string chargerId, string connectionId, byte[] frame, CancellationToken ct = default)
        {
            var actions = Queue.FromCore(frame);
            var delivered = true;
            foreach (var next in actions.ToCharger)
            {
                delivered &= await sink.SendAsync(chargerId, connectionId, next, ct);
            }

            return delivered;
        }

        public Task CloseAsync(string chargerId, string reason, CancellationToken ct = default)
            => sink.CloseAsync(chargerId, reason, ct);
    }

    private sealed class RecordingConnections : IChargerConnections
    {
        private readonly ConcurrentQueue<SentConnection> _sent = new();

        public IReadOnlyList<SentConnection> Sent => _sent.ToArray();

        public Task<bool> SendAsync(string chargerId, string connectionId, byte[] frame, CancellationToken ct = default)
        {
            _sent.Enqueue(new SentConnection(chargerId, connectionId, frame));
            return Task.FromResult(true);
        }

        public Task CloseAsync(string chargerId, string reason, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class TestErrorVocabulary(
        string formatViolation,
        string occurrenceConstraintViolation) : IOcppErrorVocabulary
    {
        public string FormatViolation { get; } = formatViolation;
        public string OccurrenceConstraintViolation { get; } = occurrenceConstraintViolation;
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

        public string Action { get; } = action;
        public int ResponseCount => Volatile.Read(ref _responseCount);

        public Task<ExecutionOutcome> HandleResponse(string clientIdentifier, OcppCallResult result)
        {
            Interlocked.Increment(ref _responseCount);
            return Task.FromResult(new ExecutionOutcome(false, null));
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

    private sealed class TestRouterServices : IRouterServices
    {
        public Task<bool> ValidateChargingStationAvailability(string clientIdentifier) =>
            Task.FromResult(true);
    }
}
