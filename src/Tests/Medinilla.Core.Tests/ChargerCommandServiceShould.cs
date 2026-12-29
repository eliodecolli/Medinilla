using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.Exceptions;
using Medinilla.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Medinilla.Core.Tests;

public class ChargerCommandServiceShould
{
    private const string ClientIdentifier = "station-1";
    private const string Protocol = "ocpp-test";
    private static readonly Guid AuthorizationUserId = Guid.Parse("a37cb4ac-0445-41aa-a106-80224a3b2fbb");

    [Fact]
    public async Task ResolveOperationsByTheRouteProtocolAndIssueATokenForStart()
    {
        var token = new IssuedToken(
            "central-token",
            IdTokenType.Central,
            new DateTime(2026, 1, 2, 15, 0, 0, DateTimeKind.Utc));
        var tokens = new Mock<IIdTokenService>(MockBehavior.Strict);
        tokens.Setup(t => t.GenerateCentralToken(
                ClientIdentifier,
                AuthorizationUserId,
                3600,
                "msg-1"))
            .ReturnsAsync(token);
        var routes = RoutesReturning(Protocol);
        var operations = new Mock<IChargerOperations>(MockBehavior.Strict);
        ChargerStartRequest? started = null;
        operations.Setup(o => o.CheckStart(It.IsAny<ChargerStartCommand>()));
        operations.Setup(o => o.StartAsync(It.IsAny<ChargerStartRequest>()))
            .Callback<ChargerStartRequest>(request => started = request)
            .Returns(Task.CompletedTask);
        var otherOperations = new Mock<IChargerOperations>(MockBehavior.Strict);
        using var provider = BuildProvider(
            tokens.Object,
            routes.Object,
            [(Protocol, operations.Object), ("ocpp-other", otherOperations.Object)]);
        using var scope = provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IChargerCommandService>();

        var result = await service.StartAsync(new ChargerStartCommand(
            ClientIdentifier,
            EvseId: 2,
            ConnectorId: 1,
            RemoteStartId: 42,
            AuthorizationUserId,
            DurationSeconds: 3600,
            MessageId: "msg-1"));

        Assert.Equal(token, result.Token);
        Assert.Equal("msg-1", result.CorrelationId);
        Assert.Equal(
            new ChargerStartRequest(ClientIdentifier, 2, 1, 42, token, "msg-1"),
            started);
        tokens.Verify(t => t.GenerateCentralToken(
            ClientIdentifier,
            AuthorizationUserId,
            3600,
            "msg-1"), Times.Once);
        operations.Verify(o => o.CheckStart(It.IsAny<ChargerStartCommand>()), Times.Once);
        operations.Verify(o => o.StartAsync(It.IsAny<ChargerStartRequest>()), Times.Once);
        operations.VerifyNoOtherCalls();
        otherOperations.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task NotGenerateATokenWhenCheckStartRefusesTheStart()
    {
        var tokens = new Mock<IIdTokenService>(MockBehavior.Strict);
        var routes = RoutesReturning(Protocol);
        var operations = new Mock<IChargerOperations>(MockBehavior.Strict);
        operations.Setup(o => o.CheckStart(It.IsAny<ChargerStartCommand>()))
            .Throws(new InvalidChargerCommandException("connector_id is not supported for OCPP protocol 'ocpp2.0.1'."));
        using var provider = BuildProvider(tokens.Object, routes.Object, [(Protocol, operations.Object)]);
        using var scope = provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IChargerCommandService>();

        var exception = await Assert.ThrowsAsync<InvalidChargerCommandException>(() => service.StartAsync(new ChargerStartCommand(
            ClientIdentifier,
            EvseId: 2,
            ConnectorId: 1,
            RemoteStartId: 42,
            AuthorizationUserId,
            DurationSeconds: 3600,
            MessageId: "msg-1")));

        Assert.Contains("connector_id", exception.Message);
        operations.Verify(o => o.CheckStart(It.IsAny<ChargerStartCommand>()), Times.Once);
        operations.VerifyNoOtherCalls();
        tokens.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ForwardStopAndResetToTheRouteProtocolOperations()
    {
        var tokens = new Mock<IIdTokenService>(MockBehavior.Strict);
        var routes = RoutesReturning(Protocol);
        var stop = new ChargerStopRequest(ClientIdentifier, "tx-1", "msg-stop");
        var reset = new ChargerResetRequest(ClientIdentifier, ChargerResetMode.WhenIdle, 2, "msg-reset");
        var operations = new Mock<IChargerOperations>(MockBehavior.Strict);
        operations.Setup(o => o.StopAsync(stop)).Returns(Task.CompletedTask);
        operations.Setup(o => o.ResetAsync(reset)).Returns(Task.CompletedTask);
        using var provider = BuildProvider(tokens.Object, routes.Object, [(Protocol, operations.Object)]);
        using var scope = provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IChargerCommandService>();

        await service.StopAsync(stop);
        await service.ResetAsync(reset);

        operations.Verify(o => o.StopAsync(stop), Times.Once);
        operations.Verify(o => o.ResetAsync(reset), Times.Once);
        operations.VerifyNoOtherCalls();
        tokens.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ThrowNotConnectedForEveryOperationWhenThereIsNoRoute()
    {
        var tokens = new Mock<IIdTokenService>(MockBehavior.Strict);
        var routes = new Mock<IChargerRouteTable>(MockBehavior.Strict);
        routes.Setup(r => r.GetAsync(ClientIdentifier, It.IsAny<CancellationToken>()))
            .ReturnsAsync((ChargerRoute?)null);
        using var provider = BuildProvider(tokens.Object, routes.Object, []);
        using var scope = provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IChargerCommandService>();

        await Assert.ThrowsAsync<ChargerNotConnectedException>(() => service.StartAsync(new ChargerStartCommand(
            ClientIdentifier,
            EvseId: null,
            ConnectorId: null,
            RemoteStartId: 42,
            AuthorizationUserId,
            DurationSeconds: 3600,
            MessageId: "msg-1")));
        await Assert.ThrowsAsync<ChargerNotConnectedException>(
            () => service.StopAsync(new ChargerStopRequest(ClientIdentifier, "tx-1", "msg-2")));
        await Assert.ThrowsAsync<ChargerNotConnectedException>(
            () => service.ResetAsync(new ChargerResetRequest(ClientIdentifier, ChargerResetMode.Graceful, null, "msg-3")));

        tokens.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ThrowAClearErrorForEveryOperationWhenTheRouteProtocolHasNoOperations()
    {
        var tokens = new Mock<IIdTokenService>(MockBehavior.Strict);
        var routes = RoutesReturning("ocpp-missing");
        using var provider = BuildProvider(tokens.Object, routes.Object, []);
        using var scope = provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IChargerCommandService>();

        var start = await Assert.ThrowsAsync<OcppProtocolNotSupportedException>(() => service.StartAsync(new ChargerStartCommand(
            ClientIdentifier,
            EvseId: null,
            ConnectorId: null,
            RemoteStartId: 42,
            AuthorizationUserId,
            DurationSeconds: 3600,
            MessageId: "msg-1")));
        var stop = await Assert.ThrowsAsync<OcppProtocolNotSupportedException>(
            () => service.StopAsync(new ChargerStopRequest(ClientIdentifier, "tx-1", "msg-2")));
        var reset = await Assert.ThrowsAsync<OcppProtocolNotSupportedException>(
            () => service.ResetAsync(new ChargerResetRequest(ClientIdentifier, ChargerResetMode.Graceful, null, "msg-3")));

        Assert.Contains("ocpp-missing", start.Message);
        Assert.Contains("ocpp-missing", stop.Message);
        Assert.Contains("ocpp-missing", reset.Message);
        Assert.Contains("not supported", start.Message);
        Assert.Equal("ocpp-missing", start.Protocol);
        tokens.VerifyNoOtherCalls();
    }

    private static Mock<IChargerRouteTable> RoutesReturning(string protocol)
    {
        var routes = new Mock<IChargerRouteTable>(MockBehavior.Strict);
        routes.Setup(r => r.GetAsync(ClientIdentifier, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChargerRoute("reply", "conn-1", protocol));
        return routes;
    }

    private static ServiceProvider BuildProvider(
        IIdTokenService tokenService,
        IChargerRouteTable routeTable,
        IEnumerable<(string Name, IChargerOperations Operations)> operations)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => tokenService);
        services.AddScoped(_ => routeTable);
        services.AddScoped<IChargerCommandService, ChargerCommandService>();

        foreach (var (name, implementation) in operations)
        {
            services.AddKeyedScoped<IChargerOperations>(name, (_, _) => implementation);
        }

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }
}
