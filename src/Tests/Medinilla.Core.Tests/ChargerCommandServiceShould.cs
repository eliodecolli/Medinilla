using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.Routing;
using Medinilla.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace Medinilla.Core.Tests;

public class ChargerCommandServiceShould
{
    private const string ClientIdentifier = "station-1";
    private static readonly Guid AuthorizationUserId = Guid.Parse("a37cb4ac-0445-41aa-a106-80224a3b2fbb");
    private static readonly OcppProtocolProfile Profile = new(
        "ocpp-test",
        new TestErrorVocabulary(),
        ReplyToUnknownMessageType: true);

    [Fact]
    public async Task UseTheSingleRegisteredProtocolAndIssueATokenForStart()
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
        var operations = new Mock<IChargerOperations>(MockBehavior.Strict);
        ChargerStartRequest? started = null;
        operations.Setup(o => o.StartAsync(It.IsAny<ChargerStartRequest>()))
            .Callback<ChargerStartRequest>(request => started = request)
            .Returns(Task.CompletedTask);
        using var provider = BuildProvider(tokens.Object, [Profile], [(Profile.Name, operations.Object)]);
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
        operations.Verify(o => o.StartAsync(It.IsAny<ChargerStartRequest>()), Times.Once);
        operations.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ForwardStopAndResetToTheSingleRegisteredProtocol()
    {
        var tokens = new Mock<IIdTokenService>(MockBehavior.Strict);
        var stop = new ChargerStopRequest(ClientIdentifier, "tx-1", "msg-stop");
        var reset = new ChargerResetRequest(ClientIdentifier, ChargerResetMode.WhenIdle, 2, "msg-reset");
        var operations = new Mock<IChargerOperations>(MockBehavior.Strict);
        operations.Setup(o => o.StopAsync(stop)).Returns(Task.CompletedTask);
        operations.Setup(o => o.ResetAsync(reset)).Returns(Task.CompletedTask);
        using var provider = BuildProvider(tokens.Object, [Profile], [(Profile.Name, operations.Object)]);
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
    public async Task ThrowForEveryOperationWhenNoProtocolIsRegistered()
    {
        var tokens = new Mock<IIdTokenService>(MockBehavior.Strict);
        using var provider = BuildProvider(tokens.Object, [], []);
        using var scope = provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IChargerCommandService>();

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.StartAsync(new ChargerStartCommand(
            ClientIdentifier,
            EvseId: null,
            ConnectorId: null,
            RemoteStartId: 42,
            AuthorizationUserId,
            DurationSeconds: 3600,
            MessageId: "msg-1")));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.StopAsync(new ChargerStopRequest(ClientIdentifier, "tx-1", "msg-2")));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ResetAsync(new ChargerResetRequest(ClientIdentifier, ChargerResetMode.Graceful, null, "msg-3")));

        tokens.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ThrowForEveryOperationWhenMoreThanOneProtocolIsRegistered()
    {
        var tokens = new Mock<IIdTokenService>(MockBehavior.Strict);
        var otherProfile = new OcppProtocolProfile(
            "ocpp-other",
            new TestErrorVocabulary(),
            ReplyToUnknownMessageType: false);
        var firstOperations = new Mock<IChargerOperations>(MockBehavior.Strict);
        var secondOperations = new Mock<IChargerOperations>(MockBehavior.Strict);
        using var provider = BuildProvider(
            tokens.Object,
            [Profile, otherProfile],
            [(Profile.Name, firstOperations.Object), (otherProfile.Name, secondOperations.Object)]);
        using var scope = provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<IChargerCommandService>();

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.StartAsync(new ChargerStartCommand(
            ClientIdentifier,
            EvseId: null,
            ConnectorId: null,
            RemoteStartId: 42,
            AuthorizationUserId,
            DurationSeconds: 3600,
            MessageId: "msg-1")));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.StopAsync(new ChargerStopRequest(ClientIdentifier, "tx-1", "msg-2")));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.ResetAsync(new ChargerResetRequest(ClientIdentifier, ChargerResetMode.Graceful, null, "msg-3")));

        firstOperations.VerifyNoOtherCalls();
        secondOperations.VerifyNoOtherCalls();
        tokens.VerifyNoOtherCalls();
    }

    private static ServiceProvider BuildProvider(
        IIdTokenService tokenService,
        IEnumerable<OcppProtocolProfile> profiles,
        IEnumerable<(string Name, IChargerOperations Operations)> operations)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => tokenService);
        services.AddScoped<IChargerCommandService, ChargerCommandService>();
        foreach (var profile in profiles)
        {
            services.AddOcppProtocol(profile);
        }

        foreach (var (name, implementation) in operations)
        {
            services.AddKeyedScoped<IChargerOperations>(name, (_, _) => implementation);
        }

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    private sealed class TestErrorVocabulary : IOcppErrorVocabulary
    {
        public string FormatViolation => "FormatViolation";
        public string OccurrenceConstraintViolation => "OccurrenceConstraintViolation";
    }
}
