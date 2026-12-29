using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.Events;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Abstractions.Transport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Medinilla.Transport.InProcess.Tests;

public class InProcessTransportShould
{
    private const string CHARGER = "CHARGER-A";
    private const string CONNECTION = "conn-1";
    private const string PROTOCOL = OcppProtocols.Ocpp201;

    private static readonly ChargerSession Session = new(CHARGER, CONNECTION, PROTOCOL);

    private static (ServiceProvider Provider, FakeCallRouter Router, FakeConnections Connections) BuildServices()
    {
        var router = new FakeCallRouter();
        var connections = new FakeConnections();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInProcessTransport();
        services.AddKeyedSingleton<IOcppCallRouter>(PROTOCOL, router);
        services.AddSingleton<IChargerConnections>(connections);
        return (services.BuildServiceProvider(), router, connections);
    }

    [Fact]
    public async Task ConnectRegistersTheInProcessRouteWithoutCallingTheRouter()
    {
        var (provider, router, _) = BuildServices();
        await using var _provider = provider;

        await provider.GetRequiredService<IChargerIngress>().ConnectAsync(Session);

        var route = await provider.GetRequiredService<IChargerRouteTable>().GetAsync(CHARGER);
        Assert.Equal(new ChargerRoute(InProcessTransport.RoutingKey, CONNECTION, PROTOCOL), route);
        Assert.Empty(router.Frames);
        Assert.Empty(router.Disconnects);
    }

    [Fact]
    public async Task FrameCallsHandleFrameWithTheFrameBytes()
    {
        var (provider, router, _) = BuildServices();
        await using var _provider = provider;
        var frame = new byte[] { 1, 2, 3, 4 };

        await provider.GetRequiredService<IChargerIngress>().FrameAsync(Session, frame);

        var ingressFrame = Assert.Single(router.Frames);
        Assert.Equal(CHARGER, ingressFrame.ChargerId);
        Assert.Equal(CONNECTION, ingressFrame.ConnectionId);
        Assert.Equal(InProcessTransport.RoutingKey, ingressFrame.RoutingKey);
        Assert.Equal(frame, ingressFrame.Payload);
    }

    [Fact]
    public async Task DisconnectUnregistersTheRouteThenCallsHandleDisconnect()
    {
        var (provider, router, _) = BuildServices();
        await using var _provider = provider;
        var table = provider.GetRequiredService<IChargerRouteTable>();
        var ingress = provider.GetRequiredService<IChargerIngress>();
        await ingress.ConnectAsync(Session);
        Assert.NotNull(await table.GetAsync(CHARGER));

        ChargerRoute? routeAtDisconnect = null;
        router.OnDisconnect = async (charger, _) => routeAtDisconnect = await table.GetAsync(charger);

        await ingress.DisconnectAsync(Session);

        Assert.Null(routeAtDisconnect);
        Assert.Null(await table.GetAsync(CHARGER));
        var disconnected = Assert.Single(router.Disconnects);
        Assert.Equal(CHARGER, disconnected.ChargerId);
        Assert.Equal(CONNECTION, disconnected.ConnectionId);
    }

    [Fact]
    public async Task TransportSendsTheFrameToTheConnection()
    {
        var (provider, _, connections) = BuildServices();
        await using var _provider = provider;
        var frame = new byte[] { 5, 6, 7, 8 };
        var to = new ChargerRoute(InProcessTransport.RoutingKey, CONNECTION, PROTOCOL);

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
        var to = new ChargerRoute(InProcessTransport.RoutingKey, CONNECTION, PROTOCOL);

        await provider.GetRequiredService<IChargerTransport>().SendAsync(CHARGER, to, [1]);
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
    public void StatefulServicesAreSharedAcrossScopes()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInProcessTransport();
        using var provider = services.BuildServiceProvider();
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();

        Assert.IsType<InMemoryChargerRouteTable>(
            first.ServiceProvider.GetRequiredService<IChargerRouteTable>());
        Assert.Same(
            first.ServiceProvider.GetRequiredService<IChargerRouteTable>(),
            second.ServiceProvider.GetRequiredService<IChargerRouteTable>());
        Assert.IsType<InMemoryRoutingTable>(
            first.ServiceProvider.GetRequiredService<BaseOcppRoutingTable>());
        Assert.Same(
            first.ServiceProvider.GetRequiredService<InMemoryEventChannel>(),
            first.ServiceProvider.GetRequiredService<IChargerEventPublisher>());
        Assert.Same(
            first.ServiceProvider.GetRequiredService<InMemoryEventChannel>(),
            first.ServiceProvider.GetRequiredService<IChargerEventFeed>());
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

        public Task CloseAsync(string chargerId, string reason, CancellationToken ct = default)
            => Task.CompletedTask;
    }
}
