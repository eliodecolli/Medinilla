using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.Events;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Abstractions.Transport;
using Medinilla.Core.Abstractions.WAMP;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Medinilla.Transport.InProcess.Tests;

public class InProcessTransportShould
{
    private const string CHARGER = "CHARGER-A";
    private const string CONNECTION = "conn-1";
    private const string PROTOCOL = OcppProtocols.Ocpp201;
    private const long CONNECTED_AT = 1_730_000_000_000L;

    private static readonly ChargerSession Session = new(CHARGER, CONNECTION, PROTOCOL, CONNECTED_AT);

    private static (ServiceProvider Provider, FakeRouter Router, FakeConnections Connections) BuildServices()
    {
        var router = new FakeRouter();
        var connections = new FakeConnections();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInProcessTransport();
        services.AddInProcessReadyWorker();
        services.AddKeyedSingleton<IOcppCallRouter>(PROTOCOL, router);
        services.AddSingleton<IChargerConnections>(connections);
        return (services.BuildServiceProvider(), router, connections);
    }

    [Fact]
    public async Task ConnectCallsHandleConnectWithTheInProcessRoutingKey()
    {
        var (provider, router, _) = BuildServices();
        await using var _provider = provider;

        await provider.GetRequiredService<IChargerIngress>().ConnectAsync(Session);

        Assert.Equal(CHARGER, router.ConnectedChargerId);
        var connection = Assert.IsType<ChargerConnection>(router.Connection);
        Assert.Equal(InProcessTransport.RoutingKey, connection.RoutingKey);
        Assert.Equal(CONNECTION, connection.ConnectionId);
        Assert.Equal(CONNECTED_AT, connection.ConnectedAtUnixMs);
    }

    [Fact]
    public async Task FrameCallsHandleFrameWithTheFrameBytes()
    {
        var (provider, router, _) = BuildServices();
        await using var _provider = provider;
        var frame = new byte[] { 1, 2, 3, 4 };

        await provider.GetRequiredService<IChargerIngress>().FrameAsync(Session, frame);

        var ingressFrame = Assert.IsType<IngressFrame>(router.Frame);
        Assert.Equal(CHARGER, ingressFrame.ChargerId);
        Assert.Equal(CONNECTION, ingressFrame.ConnectionId);
        Assert.Equal(InProcessTransport.RoutingKey, ingressFrame.RoutingKey);
        Assert.Equal(CONNECTED_AT, ingressFrame.ConnectedAtUnixMs);
        Assert.Equal(frame, ingressFrame.Payload);
    }

    [Fact]
    public async Task DisconnectCallsHandleDisconnect()
    {
        var (provider, router, _) = BuildServices();
        await using var _provider = provider;

        await provider.GetRequiredService<IChargerIngress>().DisconnectAsync(Session);

        Assert.Equal(CHARGER, router.DisconnectedChargerId);
        Assert.Equal(CONNECTION, router.DisconnectedConnectionId);
    }

    [Fact]
    public async Task TransportSendsTheFrameToTheConnection()
    {
        var (provider, _, connections) = BuildServices();
        await using var _provider = provider;
        var frame = new byte[] { 5, 6, 7, 8 };
        var to = new ChargerConnection(InProcessTransport.RoutingKey, CONNECTION, CONNECTED_AT);

        await provider.GetRequiredService<IChargerTransport>().SendAsync(CHARGER, to, frame);

        Assert.Equal(CHARGER, connections.ChargerId);
        Assert.Equal(CONNECTION, connections.ConnectionId);
        Assert.Equal(frame, connections.Frame);
        Assert.True(connections.Result);
    }

    [Fact]
    public async Task TransportDoesNotThrowWhenTheConnectionIsMissing()
    {
        var (provider, _, connections) = BuildServices();
        await using var _provider = provider;
        connections.Result = false;
        var to = new ChargerConnection(InProcessTransport.RoutingKey, CONNECTION, CONNECTED_AT);

        await provider.GetRequiredService<IChargerTransport>().SendAsync(CHARGER, to, [1]);
    }

    [Fact]
    public async Task EnqueueDispatchesReadyThroughTheWorker()
    {
        var (provider, router, _) = BuildServices();
        await using var _provider = provider;
        var hostedServices = provider.GetServices<IHostedService>().ToList();
        Assert.Single(hostedServices);

        foreach (var service in hostedServices)
        {
            await service.StartAsync(CancellationToken.None);
        }

        try
        {
            await provider.GetRequiredService<IOutboundCallQueue>().EnqueueAsync(
                CHARGER,
                new OutboundCall("m-1", "Reset", [1, 2, 3]));

            var dispatched = await router.ReadyDispatch.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(CHARGER, dispatched);
        }
        finally
        {
            foreach (var service in hostedServices)
            {
                await service.StopAsync(CancellationToken.None);
            }
        }
    }

    [Fact]
    public void AddInProcessTransportAloneRegistersNoHostedService()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInProcessTransport();
        using var provider = services.BuildServiceProvider();

        Assert.Empty(provider.GetServices<IHostedService>());
    }

    [Fact]
    public void AddInProcessReadyWorkerRegistersExactlyOneHostedService()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInProcessTransport();
        services.AddInProcessReadyWorker();
        using var provider = services.BuildServiceProvider();

        var hostedService = Assert.Single(provider.GetServices<IHostedService>());
        Assert.IsType<InProcessReadyWorker>(hostedService);
    }

    [Fact]
    public void StatefulServicesAreSharedAcrossScopes()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInProcessTransport();
        using var provider = services.BuildServiceProvider();
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();

        Assert.Same(
            first.ServiceProvider.GetRequiredService<ICallStateStore>(),
            second.ServiceProvider.GetRequiredService<ICallStateStore>());
        Assert.Same(
            first.ServiceProvider.GetRequiredService<IChargerLocationStore>(),
            second.ServiceProvider.GetRequiredService<IChargerLocationStore>());
        Assert.Same(
            first.ServiceProvider.GetRequiredService<IOutboundCallQueue>(),
            second.ServiceProvider.GetRequiredService<IOutboundCallQueue>());
        Assert.Same(
            first.ServiceProvider.GetRequiredService<InProcessReadyReader>(),
            second.ServiceProvider.GetRequiredService<InProcessReadyReader>());
        Assert.IsType<InMemoryRoutingTable>(
            first.ServiceProvider.GetRequiredService<BaseOcppRoutingTable>());
        Assert.Same(
            first.ServiceProvider.GetRequiredService<InMemoryEventChannel>(),
            first.ServiceProvider.GetRequiredService<IChargerEventPublisher>());
        Assert.Same(
            first.ServiceProvider.GetRequiredService<InMemoryEventChannel>(),
            first.ServiceProvider.GetRequiredService<IChargerEventFeed>());
    }

    private sealed class FakeRouter : IOcppCallRouter
    {
        public string? ConnectedChargerId { get; private set; }
        public ChargerConnection? Connection { get; private set; }
        public IngressFrame? Frame { get; private set; }
        public string? DisconnectedChargerId { get; private set; }
        public string? DisconnectedConnectionId { get; private set; }
        public TaskCompletionSource<string> ReadyDispatch { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task HandleConnectAsync(string chargerId, ChargerConnection connection, CancellationToken ct = default)
        {
            ConnectedChargerId = chargerId;
            Connection = connection;
            return Task.CompletedTask;
        }

        public Task HandleFrameAsync(IngressFrame frame, CancellationToken ct = default)
        {
            Frame = frame;
            return Task.CompletedTask;
        }

        public Task HandleDisconnectAsync(string chargerId, string connectionId, CancellationToken ct = default)
        {
            DisconnectedChargerId = chargerId;
            DisconnectedConnectionId = connectionId;
            return Task.CompletedTask;
        }

        public Task SubmitCallAsync(string chargerId, OcppCallRequest request, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task DispatchReadyAsync(string chargerId, CancellationToken ct = default)
        {
            ReadyDispatch.TrySetResult(chargerId);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeConnections : IChargerConnections
    {
        public string? ChargerId { get; private set; }
        public string? ConnectionId { get; private set; }
        public byte[]? Frame { get; private set; }
        public bool Result { get; set; } = true;

        public Task<bool> SendAsync(string chargerId, string connectionId, byte[] frame, CancellationToken ct = default)
        {
            ChargerId = chargerId;
            ConnectionId = connectionId;
            Frame = frame;
            return Task.FromResult(Result);
        }
    }
}
