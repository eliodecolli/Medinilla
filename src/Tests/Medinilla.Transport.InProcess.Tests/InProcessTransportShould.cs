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
    private const long CONNECTED_AT = 1_730_000_000_000L;

    private static readonly ChargerSession Session = new(CHARGER, CONNECTION, PROTOCOL, CONNECTED_AT);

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
    public async Task ConnectCallsHandleConnectWithTheInProcessRoutingKey()
    {
        var (provider, router, _) = BuildServices();
        await using var _provider = provider;

        await provider.GetRequiredService<IChargerIngress>().ConnectAsync(Session);

        var connected = Assert.Single(router.Connects);
        Assert.Equal(CHARGER, connected.ChargerId);
        Assert.Equal(InProcessTransport.RoutingKey, connected.Connection.RoutingKey);
        Assert.Equal(CONNECTION, connected.Connection.ConnectionId);
        Assert.Equal(CONNECTED_AT, connected.Connection.ConnectedAtUnixMs);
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
        Assert.Equal(CONNECTED_AT, ingressFrame.ConnectedAtUnixMs);
        Assert.Equal(frame, ingressFrame.Payload);
    }

    [Fact]
    public async Task DisconnectCallsHandleDisconnect()
    {
        var (provider, router, _) = BuildServices();
        await using var _provider = provider;

        await provider.GetRequiredService<IChargerIngress>().DisconnectAsync(Session);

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

        Assert.Same(
            first.ServiceProvider.GetRequiredService<IChargerLocationStore>(),
            second.ServiceProvider.GetRequiredService<IChargerLocationStore>());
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
    }
}
