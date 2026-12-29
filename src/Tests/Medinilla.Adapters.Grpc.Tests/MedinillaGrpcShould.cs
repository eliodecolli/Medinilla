using Medinilla.Core.Abstractions;
using Medinilla.Adapters.Grpc.Contracts;
using Medinilla.Adapters.Grpc.Contracts.Service;
using Medinilla.Adapters.Grpc.Services;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.DataAccess.Exceptions;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.Exceptions;
using Medinilla.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;

namespace Medinilla.Adapters.Grpc.Tests;

public class MedinillaGrpcShould : IDisposable
{
    private const string ClientIdentifier = "station-1";
    private static readonly Guid AuthorizationUserId = Guid.Parse("a37cb4ac-0445-41aa-a106-80224a3b2fbb");
    private readonly Mock<IChargerCommandService> _commands = new(MockBehavior.Strict);
    private readonly Mock<ICommandExecutionService> _executions = new();
    private readonly Mock<IDisposable> _disposableCommands;
    private readonly Mock<ILogger<MedinillaGrpc>> _logger = new();
    private readonly ThrowingCallRouter _router = new();
    private readonly ServiceProvider _provider;
    private readonly MedinillaGrpc _service;

    public MedinillaGrpcShould()
    {
        _disposableCommands = _commands.As<IDisposable>();
        _disposableCommands.Setup(s => s.Dispose());
        var services = new ServiceCollection();
        services.AddScoped(_ => _commands.Object);
        services.AddScoped(_ => _executions.Object);
        services.AddKeyedSingleton<IOcppCallRouter>(OcppProtocols.Ocpp201, _router);
        _provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        _service = new MedinillaGrpc(_logger.Object, _provider);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task RejectInvalidAuthorizationUserIdsBeforeGeneratingAToken(string userId)
    {
        var request = CreateRequest();
        request.AuthorizationUserId = userId;

        var response = await _service.RequestStartTransaction(request, null!);

        AssertFailure(response, "authorization_user_id must be a valid, non-empty GUID.");
        _commands.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(long.MaxValue)]
    [InlineData(long.MinValue)]
    public async Task RejectInvalidDurationsBeforeGeneratingAToken(long durationSeconds)
    {
        var request = CreateRequest();
        request.DurationSeconds = durationSeconds;

        var response = await _service.RequestStartTransaction(request, null!);

        AssertFailure(response, "duration_seconds must be positive and produce a valid expiry date.");
        _commands.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task RejectMissingClientIdentifiersBeforeGeneratingAToken(string clientIdentifier)
    {
        var request = CreateRequest();
        request.ClientIdentifier = clientIdentifier;

        var response = await _service.RequestStartTransaction(request, null!);

        AssertFailure(response, "client_identifier is required.");
        _commands.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ReturnAClearErrorWhenTheAuthorizationUserDoesNotExist()
    {
        GivenStartFails(new AuthorizationUserNotFoundException());

        var response = await _service.RequestStartTransaction(CreateRequest(), null!);

        AssertFailure(response, "Authorization user not found for this charging station.");
        _commands.Verify(c => c.StartAsync(It.IsAny<ChargerStartCommand>()), Times.Once);
        _disposableCommands.Verify(s => s.Dispose(), Times.Once);
    }

    [Fact]
    public async Task ReturnAClearErrorWhenTheChargingStationDoesNotExist()
    {
        GivenStartFails(new AggregateRootNotFoundException("Internal database lookup details"));

        var response = await _service.RequestStartTransaction(CreateRequest(), null!);

        AssertFailure(response, "Charging station not found.");
        _commands.Verify(c => c.StartAsync(It.IsAny<ChargerStartCommand>()), Times.Once);
        _disposableCommands.Verify(s => s.Dispose(), Times.Once);
    }

    [Theory]
    [InlineData("configuration")]
    [InlineData("signing")]
    [InlineData("persistence")]
    public async Task LogUnexpectedGenerationFailuresWithoutLeakingTheirDetails(string failure)
    {
        const string privateDetails = "Sensitive internal configuration or database details";
        Exception exception = failure switch
        {
            "configuration" => new FileNotFoundException(privateDetails),
            "signing" => new ArgumentException(privateDetails),
            "persistence" => new DbUpdateException(privateDetails),
            _ => throw new ArgumentOutOfRangeException(nameof(failure)),
        };
        GivenStartFails(exception);

        var response = await _service.RequestStartTransaction(CreateRequest(), null!);

        AssertFailure(response, "Unable to start transaction due to an internal error.");
        _commands.Verify(c => c.StartAsync(It.IsAny<ChargerStartCommand>()), Times.Once);
        _disposableCommands.Verify(s => s.Dispose(), Times.Once);
        VerifyErrorLogged(exception);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(null)]
    public async Task MapTheStartRequestAndReturnTheIssuedToken(int? evseId)
    {
        var token = new IssuedToken(
            "generated-central-token",
            IdTokenType.Central,
            new DateTime(2026, 1, 2, 15, 0, 0, DateTimeKind.Utc));
        ChargerStartCommand? submitted = null;
        _commands.Setup(c => c.StartAsync(It.IsAny<ChargerStartCommand>()))
            .Callback<ChargerStartCommand>(command => submitted = command)
            .ReturnsAsync((ChargerStartCommand command) => new ChargerStartResult(token, command.MessageId));

        var response = await _service.RequestStartTransaction(CreateRequest(evseId), null!);

        Assert.False(response.Error.HasError);
        Assert.Equal(token.Token, response.Token.Token);
        Assert.Equal("Central", response.Token.Type);
        Assert.Null(response.Token.AdditionalInfo);
        Assert.NotNull(submitted);
        Assert.Equal(submitted.MessageId, response.CorrelationId);
        Assert.True(Guid.TryParse(response.CorrelationId, out _));
        Assert.Equal(ClientIdentifier, submitted.ClientIdentifier);
        Assert.Equal(evseId, submitted.EvseId);
        Assert.Null(submitted.ConnectorId);
        Assert.Equal(42, submitted.RemoteStartId);
        Assert.Equal(AuthorizationUserId, submitted.AuthorizationUserId);
        Assert.Equal(3600, submitted.DurationSeconds);
        _commands.Verify(c => c.StartAsync(It.IsAny<ChargerStartCommand>()), Times.Once);
        _disposableCommands.Verify(s => s.Dispose(), Times.Once);
    }

    [Fact]
    public async Task MapTheOptionalConnectorIdOnStart()
    {
        var token = new IssuedToken(
            "generated-central-token",
            IdTokenType.Central,
            new DateTime(2026, 1, 2, 15, 0, 0, DateTimeKind.Utc));
        ChargerStartCommand? submitted = null;
        _commands.Setup(c => c.StartAsync(It.IsAny<ChargerStartCommand>()))
            .Callback<ChargerStartCommand>(command => submitted = command)
            .ReturnsAsync((ChargerStartCommand command) => new ChargerStartResult(token, command.MessageId));

        var response = await _service.RequestStartTransaction(
            CreateRequest(evseId: null, connectorId: 3),
            null!);

        Assert.False(response.Error.HasError);
        Assert.NotNull(submitted);
        Assert.Null(submitted.EvseId);
        Assert.Equal(3, submitted.ConnectorId);
    }

    [Fact]
    public async Task ReturnTheArgumentRefusalMessageForStart()
    {
        const string message = "connector_id is not supported for OCPP protocol 'ocpp2.0.1'.";
        GivenStartFails(new InvalidChargerCommandException(message));

        var response = await _service.RequestStartTransaction(CreateRequest(), null!);

        AssertFailure(response, message);
        _commands.Verify(c => c.StartAsync(It.IsAny<ChargerStartCommand>()), Times.Once);
        _disposableCommands.Verify(s => s.Dispose(), Times.Once);
    }

    [Fact]
    public async Task ReturnCorrelationIdsForVariablesAndBaseReport()
    {
        var set = await _service.SetVariables(new SetVariablesRequest
        {
            ClientIdentifier = ClientIdentifier,
        }, null!);
        Assert.True(Guid.TryParse(set.CorrelationId, out _));
        Assert.Equal(_router.LastRequest!.MessageId, set.CorrelationId);
        Assert.Equal(OcppActionNames.SetVariables, _router.LastRequest.Action);

        var get = await _service.GetVariables(new GetVariablesRequest
        {
            ClientIdentifier = ClientIdentifier,
        }, null!);
        Assert.True(Guid.TryParse(get.CorrelationId, out _));
        Assert.Equal(_router.LastRequest!.MessageId, get.CorrelationId);
        Assert.Equal(OcppActionNames.GetVariables, _router.LastRequest.Action);

        var report = await _service.GetBaseReport(new GetBaseReportRequest
        {
            ClientIdentifier = ClientIdentifier,
        }, null!);
        Assert.True(Guid.TryParse(report.CorrelationId, out _));
        Assert.Equal(_router.LastRequest!.MessageId, report.CorrelationId);
        Assert.Equal(OcppActionNames.GetBaseReport, _router.LastRequest.Action);
    }

    [Fact]
    public async Task FetchExecutedCommandsReturnsCorrelationIdAndCompleted()
    {
        _executions.Setup(e => e.FetchExecutionsForCharger(ClientIdentifier))
            .ReturnsAsync([
                new ExecutionResult("msg-1", OcppActionNames.Reset, false, "Accepted", Completed: true),
                new ExecutionResult("msg-2", OcppActionNames.GetVariables, false, null, Completed: false),
            ]);

        var response = await _service.FetchExecutedCommands(new FetchExecutedCommandsRequest
        {
            ClientIdentifier = ClientIdentifier,
        }, null!);

        Assert.Equal(2, response.Executions.Count);
        var completed = Assert.Single(response.Executions, e => e.CorrelationId == "msg-1");
        Assert.True(completed.Completed);
        Assert.Equal(OcppActionNames.Reset, completed.ActionName);
        Assert.Equal("Accepted", completed.ErrorMessage);
        var pending = Assert.Single(response.Executions, e => e.CorrelationId == "msg-2");
        Assert.False(pending.Completed);
    }

    [Fact]
    public async Task PreserveTheNotConnectedErrorAndDisposeTheScope()
    {
        GivenStartFails(new ChargerNotConnectedException(ClientIdentifier));

        var response = await _service.RequestStartTransaction(CreateRequest(), null!);

        Assert.True(response.Error.HasError);
        Assert.Contains("NotConnected", response.Error.Message);
        Assert.Null(response.Token);
        Assert.True(Guid.TryParse(response.CorrelationId, out _));
        _disposableCommands.Verify(s => s.Dispose(), Times.Once);
    }

    [Fact]
    public async Task HideUnexpectedSubmissionErrorsAndDisposeTheScope()
    {
        var exception = new InvalidOperationException("Internal routing details");
        GivenStartFails(exception);

        var response = await _service.RequestStartTransaction(CreateRequest(), null!);

        AssertFailure(response, "Unable to start transaction due to an internal error.");
        _disposableCommands.Verify(s => s.Dispose(), Times.Once);
        VerifyErrorLogged(exception);
    }

    [Fact]
    public async Task ReturnTheProtocolErrorMessageForStartStopResetVariablesAndBaseReport()
    {
        const string message = "Charger operations are not supported for OCPP protocol 'ocpp1.6'.";
        var exception = new OcppProtocolNotSupportedException(OcppProtocols.Ocpp16, message);
        _commands.Setup(c => c.StartAsync(It.IsAny<ChargerStartCommand>())).ThrowsAsync(exception);
        _commands.Setup(c => c.StopAsync(It.IsAny<ChargerStopRequest>())).ThrowsAsync(exception);
        _commands.Setup(c => c.ResetAsync(It.IsAny<ChargerResetRequest>())).ThrowsAsync(exception);
        _router.Exception = exception;

        var start = await _service.RequestStartTransaction(CreateRequest(), null!);
        var stop = await _service.RequestStopTransaction(new RequestStopTransactionRequest
        {
            ClientIdentifier = ClientIdentifier,
            TransactionId = "tx-stop",
        }, null!);
        var reset = await _service.Reset(new ResetRequest
        {
            ClientIdentifier = ClientIdentifier,
            Type = ResetType.Graceful,
        }, null!);
        var set = await _service.SetVariables(new SetVariablesRequest
        {
            ClientIdentifier = ClientIdentifier,
        }, null!);
        var get = await _service.GetVariables(new GetVariablesRequest
        {
            ClientIdentifier = ClientIdentifier,
        }, null!);
        var report = await _service.GetBaseReport(new GetBaseReportRequest
        {
            ClientIdentifier = ClientIdentifier,
        }, null!);

        AssertFailure(start, message);
        Assert.Equal(message, stop.Error.Message);
        Assert.Equal(message, reset.Error.Message);
        Assert.Equal(message, set.Error.Message);
        Assert.Equal(message, get.Error.Message);
        Assert.Equal(message, report.Error.Message);
        Assert.True(Guid.TryParse(stop.CorrelationId, out _));
        Assert.True(Guid.TryParse(reset.CorrelationId, out _));
        Assert.True(Guid.TryParse(set.CorrelationId, out _));
        Assert.True(Guid.TryParse(get.CorrelationId, out _));
        Assert.True(Guid.TryParse(report.CorrelationId, out _));
    }

    [Fact]
    public async Task MapTheStopRequest()
    {
        ChargerStopRequest? submitted = null;
        _commands.Setup(c => c.StopAsync(It.IsAny<ChargerStopRequest>()))
            .Callback<ChargerStopRequest>(request => submitted = request)
            .Returns(Task.CompletedTask);

        var response = await _service.RequestStopTransaction(new RequestStopTransactionRequest
        {
            ClientIdentifier = ClientIdentifier,
            TransactionId = "tx-stop",
        }, null!);

        Assert.False(response.Error.HasError);
        Assert.NotNull(submitted);
        Assert.Equal(ClientIdentifier, submitted.ClientIdentifier);
        Assert.Equal("tx-stop", submitted.TransactionId);
        Assert.True(Guid.TryParse(submitted.MessageId, out _));
        Assert.Equal(submitted.MessageId, response.CorrelationId);
        _commands.Verify(c => c.StopAsync(It.IsAny<ChargerStopRequest>()), Times.Once);
        _disposableCommands.Verify(s => s.Dispose(), Times.Once);
    }

    [Theory]
    [InlineData(ResetType.Graceful, ChargerResetMode.Graceful, null)]
    [InlineData(ResetType.WhenIdle, ChargerResetMode.WhenIdle, 3)]
    [InlineData(ResetType.Forced, ChargerResetMode.Forced, 3)]
    [InlineData(ResetType.Unspecified, ChargerResetMode.Graceful, 3)]
    public async Task MapTheResetRequest(ResetType type, ChargerResetMode expectedMode, int? evseId)
    {
        ChargerResetRequest? submitted = null;
        _commands.Setup(c => c.ResetAsync(It.IsAny<ChargerResetRequest>()))
            .Callback<ChargerResetRequest>(request => submitted = request)
            .Returns(Task.CompletedTask);
        var request = new ResetRequest { ClientIdentifier = ClientIdentifier, Type = type };
        if (evseId.HasValue)
        {
            request.EvseId = evseId.Value;
        }

        var response = await _service.Reset(request, null!);

        Assert.False(response.Error.HasError);
        Assert.NotNull(submitted);
        Assert.Equal(ClientIdentifier, submitted.ClientIdentifier);
        Assert.Equal(expectedMode, submitted.Mode);
        Assert.Equal(evseId, submitted.EvseId);
        Assert.True(Guid.TryParse(submitted.MessageId, out _));
        Assert.Equal(submitted.MessageId, response.CorrelationId);
        _commands.Verify(c => c.ResetAsync(It.IsAny<ChargerResetRequest>()), Times.Once);
        _disposableCommands.Verify(s => s.Dispose(), Times.Once);
    }

    [Fact]
    public async Task PreserveNotConnectedErrorsForStopAndReset()
    {
        _commands.Setup(c => c.StopAsync(It.IsAny<ChargerStopRequest>()))
            .ThrowsAsync(new ChargerNotConnectedException(ClientIdentifier));
        _commands.Setup(c => c.ResetAsync(It.IsAny<ChargerResetRequest>()))
            .ThrowsAsync(new ChargerNotConnectedException(ClientIdentifier));

        var stop = await _service.RequestStopTransaction(new RequestStopTransactionRequest
        {
            ClientIdentifier = ClientIdentifier,
            TransactionId = "tx-stop",
        }, null!);
        var reset = await _service.Reset(new ResetRequest
        {
            ClientIdentifier = ClientIdentifier,
            Type = ResetType.Graceful,
        }, null!);

        Assert.True(stop.Error.HasError);
        Assert.Contains("NotConnected", stop.Error.Message);
        Assert.True(Guid.TryParse(stop.CorrelationId, out _));
        Assert.True(reset.Error.HasError);
        Assert.Contains("NotConnected", reset.Error.Message);
        Assert.True(Guid.TryParse(reset.CorrelationId, out _));
        _disposableCommands.Verify(s => s.Dispose(), Times.Exactly(2));
    }

    private void GivenStartFails(Exception exception)
    {
        _commands.Setup(c => c.StartAsync(It.IsAny<ChargerStartCommand>()))
            .ThrowsAsync(exception);
    }

    private static RequestStartTransactionRequest CreateRequest(int? evseId = 2, int? connectorId = null)
    {
        var request = new RequestStartTransactionRequest
        {
            ClientIdentifier = ClientIdentifier,
            AuthorizationUserId = AuthorizationUserId.ToString(),
            DurationSeconds = 3600,
            RemoteStartId = 42,
        };
        if (evseId.HasValue)
        {
            request.EvseId = evseId.Value;
        }
        if (connectorId.HasValue)
        {
            request.ConnectorId = connectorId.Value;
        }

        return request;
    }

    private static void AssertFailure(RequestStartTransactionResponse response, string message)
    {
        Assert.NotNull(response.Error);
        Assert.True(response.Error.HasError);
        Assert.Equal(message, response.Error.Message);
        Assert.Null(response.Token);
        Assert.True(Guid.TryParse(response.CorrelationId, out _));
    }

    private void VerifyErrorLogged(Exception exception) => _logger.Verify(l => l.Log(
        LogLevel.Error,
        It.IsAny<EventId>(),
        It.IsAny<It.IsAnyType>(),
        exception,
        It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);

    public void Dispose() => _provider.Dispose();

    private sealed class ThrowingCallRouter : IOcppCallRouter
    {
        public Exception? Exception { get; set; }

        public OcppCallRequest? LastRequest { get; private set; }

        public Task HandleFrameAsync(IngressFrame frame, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task HandleDisconnectAsync(string chargerId, string connectionId, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task EnsureReachableAsync(string chargerId, OcppCallRequest request, CancellationToken ct = default) =>
            Task.CompletedTask;

        public Task SubmitCallAsync(string chargerId, OcppCallRequest request, CancellationToken ct = default)
        {
            LastRequest = request;
            return Exception is null ? Task.CompletedTask : Task.FromException(Exception);
        }
    }
}
