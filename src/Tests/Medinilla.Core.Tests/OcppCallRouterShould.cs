using Medinilla.Core.Abstractions.Exceptions;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.DataAccess.Relational.Models.Authorization;
using Medinilla.Core.Exceptions;
using Medinilla.Core.Routing;
using Medinilla.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Text;
using System.Text.Json;
using DbChargingStation = Medinilla.Core.DataAccess.Relational.Models.ChargingStation;

namespace Medinilla.Core.Tests;

public class OcppCallRouterShould
{
    private readonly Mock<ILogger<OcppCallRouter>> _loggerMock = new();
    private readonly Mock<IOcppActionsFactory> _actionsFactoryMock = new();
    private readonly Mock<IOcppChargerCommandFactory> _commandsFactoryMock = new();
    private readonly Mock<IRouterServices> _routerServicesMock = new();
    private readonly Mock<ICommandExecutionService> _executionServiceMock = new();
    private readonly Mock<IChargerTransport> _transportMock = new();
    private readonly Mock<IChargerRouteTable> _routeTableMock = new();

    private const string CLIENT_ID = "TEST-CHARGER-001";
    private const string CONNECTION_ID = "connection-1";
    private const string ROUTING_KEY = "reply-queue";
    private const string PROTOCOL = "test";
    private const string KNOWN_ACTION = "Heartbeat";
    private const string UNKNOWN_ACTION = "MysteryAction";

    private static readonly ChargerRoute Route = new(ROUTING_KEY, CONNECTION_ID, PROTOCOL);

    public OcppCallRouterShould()
    {
        _routerServicesMock
            .Setup(s => s.ValidateChargingStationAvailability(CLIENT_ID))
            .ReturnsAsync(true);

        _routeTableMock
            .Setup(l => l.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Route);

        _transportMock
            .Setup(t => t.SendAsync(It.IsAny<string>(), It.IsAny<ChargerRoute>(), It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
    }

    private static OcppProtocolProfile CreateProfile(
        string formatViolation = "FormatViolation",
        string occurrenceConstraintViolation = "OccurrenceConstraintViolation",
        bool replyToUnknownMessageType = true) =>
        new(
            PROTOCOL,
            new TestErrorVocabulary(formatViolation, occurrenceConstraintViolation),
            replyToUnknownMessageType);

    private (OcppCallRouter Router, FakeRoutingTable Table) CreateSut(OcppProtocolProfile? profile = null)
    {
        var table = new FakeRoutingTable();
        var router = new OcppCallRouter(
            _loggerMock.Object,
            profile ?? CreateProfile(),
            _routerServicesMock.Object,
            _actionsFactoryMock.Object,
            _commandsFactoryMock.Object,
            table,
            _executionServiceMock.Object,
            _transportMock.Object,
            _routeTableMock.Object);
        return (router, table);
    }

    // ----------------------------------------------------------------
    // Inbound CALL
    // ----------------------------------------------------------------

    [Fact]
    public async Task HandleFrameAsync_ForBootNotification_BypassesAvailabilityValidation()
    {
        var fakeAction = new FakeAction
        {
            ActionName = "BootNotification",
            ResultToReturn = new RpcResult
            {
                Result = new OcppCallResult("msg-1", "{}"),
                ReturnToCS = true,
            },
        };
        _actionsFactoryMock.Setup(f => f.GetAction("BootNotification")).Returns(fakeAction);

        var (sut, _) = CreateSut();
        var frame = CreateFrame(BuildCall("msg-1", "BootNotification", "{}"));

        await sut.HandleFrameAsync(frame);

        Assert.Equal(1, fakeAction.ExecuteCallCount);
        _routerServicesMock.Verify(s => s.ValidateChargingStationAvailability(It.IsAny<string>()), Times.Never);
        _transportMock.Verify(t => t.SendAsync(
            CLIENT_ID,
            Route,
            It.Is<byte[]>(b => Encoding.UTF8.GetString(b) == "[3,\"msg-1\",{}]"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task HandleFrameAsync_ForCall_OnlyReadsTheRouteForTheReply()
    {
        _actionsFactoryMock.Setup(f => f.GetAction(KNOWN_ACTION)).Returns(new FakeAction
        {
            ActionName = KNOWN_ACTION,
            ResultToReturn = new RpcResult { Result = new OcppCallResult("msg-1", "{}") },
        });

        var (sut, _) = CreateSut();
        var frame = CreateFrame(BuildCall("msg-1", KNOWN_ACTION, "{}"));

        await sut.HandleFrameAsync(frame);

        _routeTableMock.Verify(
            r => r.GetAsync(CLIENT_ID, It.IsAny<CancellationToken>()), Times.Once);
        _routeTableMock.Verify(
            r => r.RegisterAsync(It.IsAny<string>(), It.IsAny<ChargerRoute>(), It.IsAny<CancellationToken>()), Times.Never);
        _routeTableMock.Verify(
            r => r.RefreshAsync(It.IsAny<string>(), It.IsAny<ChargerRoute>(), It.IsAny<CancellationToken>()), Times.Never);
        _routeTableMock.Verify(
            r => r.UnregisterAsync(It.IsAny<string>(), It.IsAny<ChargerRoute>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task HandleFrameAsync_ForUnknownAction_SendsNotImplementedError()
    {
        _actionsFactoryMock.Setup(f => f.GetAction(UNKNOWN_ACTION)).Returns((IOcppAction?)null);

        var (sut, _) = CreateSut();
        var frame = CreateFrame(BuildCall("msg-1", UNKNOWN_ACTION, "{}"));

        await sut.HandleFrameAsync(frame);

        _transportMock.Verify(t => t.SendAsync(
            CLIENT_ID,
            Route,
            It.Is<byte[]>(b =>
                Encoding.UTF8.GetString(b).Contains("msg-1") &&
                Encoding.UTF8.GetString(b).Contains(OcppCallError.ErrorCodes.NotImplemented)),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task HandleFrameAsync_WhenAvailabilityValidationFails_SendsSecurityError()
    {
        _actionsFactoryMock.Setup(f => f.GetAction(KNOWN_ACTION)).Returns(new FakeAction { ActionName = KNOWN_ACTION });
        _routerServicesMock
            .Setup(s => s.ValidateChargingStationAvailability(CLIENT_ID))
            .ReturnsAsync(false);

        var (sut, _) = CreateSut();
        var frame = CreateFrame(BuildCall("msg-1", KNOWN_ACTION, "{}"));

        await sut.HandleFrameAsync(frame);

        _transportMock.Verify(t => t.SendAsync(
            CLIENT_ID,
            Route,
            It.Is<byte[]>(b => Encoding.UTF8.GetString(b).Contains(OcppCallError.ErrorCodes.SecurityError)),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task HandleFrameAsync_WhenActionThrows_SendsInternalError()
    {
        var fakeAction = new FakeAction { ActionName = KNOWN_ACTION, ThrowOnExecute = new InvalidOperationException("boom") };
        _actionsFactoryMock.Setup(f => f.GetAction(KNOWN_ACTION)).Returns(fakeAction);

        var (sut, _) = CreateSut();
        var frame = CreateFrame(BuildCall("msg-1", KNOWN_ACTION, "{}"));

        await sut.HandleFrameAsync(frame);

        _transportMock.Verify(t => t.SendAsync(
            CLIENT_ID,
            Route,
            It.Is<byte[]>(b => Encoding.UTF8.GetString(b).Contains(OcppCallError.ErrorCodes.InternalError)),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task HandleFrameAsync_WhenActionThrowsInvalidPayload_UsesProfileFormatViolation()
    {
        var fakeAction = new FakeAction
        {
            ActionName = KNOWN_ACTION,
            ThrowOnExecute = new InvalidOcppPayloadException(typeof(object)),
        };
        _actionsFactoryMock.Setup(f => f.GetAction(KNOWN_ACTION)).Returns(fakeAction);

        var (sut, _) = CreateSut(CreateProfile(formatViolation: "FormationViolation"));
        var frame = CreateFrame(BuildCall("msg-1", KNOWN_ACTION, "{}"));

        await sut.HandleFrameAsync(frame);

        _transportMock.Verify(t => t.SendAsync(
            CLIENT_ID,
            Route,
            It.Is<byte[]>(b =>
                Encoding.UTF8.GetString(b).Contains("\"FormationViolation\"") &&
                !Encoding.UTF8.GetString(b).Contains(OcppCallError.ErrorCodes.InternalError)),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task HandleFrameAsync_WhenActionThrowsJsonException_SendsInternalError()
    {
        var fakeAction = new FakeAction
        {
            ActionName = KNOWN_ACTION,
            ThrowOnExecute = new JsonException("own data failed"),
        };
        _actionsFactoryMock.Setup(f => f.GetAction(KNOWN_ACTION)).Returns(fakeAction);

        var (sut, _) = CreateSut();
        var frame = CreateFrame(BuildCall("msg-1", KNOWN_ACTION, "{}"));

        await sut.HandleFrameAsync(frame);

        _transportMock.Verify(t => t.SendAsync(
            CLIENT_ID,
            Route,
            It.Is<byte[]>(b =>
                Encoding.UTF8.GetString(b).Contains(OcppCallError.ErrorCodes.InternalError) &&
                !Encoding.UTF8.GetString(b).Contains("FormatViolation")),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task HandleFrameAsync_WhenReplySendFails_LogsAndDoesNotThrow()
    {
        _actionsFactoryMock.Setup(f => f.GetAction(KNOWN_ACTION)).Returns(new FakeAction
        {
            ActionName = KNOWN_ACTION,
            ResultToReturn = new RpcResult { Result = new OcppCallResult("msg-1", "{}") },
        });
        _transportMock
            .Setup(t => t.SendAsync(It.IsAny<string>(), It.IsAny<ChargerRoute>(), It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("wire down"));

        var (sut, _) = CreateSut();
        var frame = CreateFrame(BuildCall("msg-1", KNOWN_ACTION, "{}"));

        await sut.HandleFrameAsync(frame);

        _loggerMock.Verify(l => l.Log(
            LogLevel.Error,
            It.IsAny<EventId>(),
            It.IsAny<It.IsAnyType>(),
            It.IsAny<Exception>(),
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
    }

    [Fact]
    public async Task HandleFrameAsync_UsesTheCurrentRouteForReplies()
    {
        var current = new ChargerRoute("current-routing", "current-connection", PROTOCOL);
        _routeTableMock
            .Setup(l => l.GetAsync(CLIENT_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(current);
        _actionsFactoryMock.Setup(f => f.GetAction(KNOWN_ACTION)).Returns(new FakeAction
        {
            ActionName = KNOWN_ACTION,
            ResultToReturn = new RpcResult { Result = new OcppCallResult("msg-1", "{}") },
        });

        var (sut, _) = CreateSut();
        var frame = CreateFrame(BuildCall("msg-1", KNOWN_ACTION, "{}"), "frame-routing", "frame-connection");

        await sut.HandleFrameAsync(frame);

        _transportMock.Verify(t => t.SendAsync(
            CLIENT_ID,
            current,
            It.IsAny<byte[]>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task HandleFrameAsync_FallsBackToTheFrameRouteWhenRouteIsMissing()
    {
        _routeTableMock
            .Setup(l => l.GetAsync(CLIENT_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync((ChargerRoute?)null);
        _actionsFactoryMock.Setup(f => f.GetAction(KNOWN_ACTION)).Returns(new FakeAction
        {
            ActionName = KNOWN_ACTION,
            ResultToReturn = new RpcResult { Result = new OcppCallResult("msg-1", "{}") },
        });

        var (sut, _) = CreateSut();
        var frame = CreateFrame(BuildCall("msg-1", KNOWN_ACTION, "{}"), "frame-routing", "frame-connection");

        await sut.HandleFrameAsync(frame);

        _transportMock.Verify(t => t.SendAsync(
            CLIENT_ID,
            new ChargerRoute("frame-routing", "frame-connection", PROTOCOL),
            It.IsAny<byte[]>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task HandleFrameAsync_ForUnsupportedMessageType_SendsMessageTypeNotSupported()
    {
        var (sut, _) = CreateSut();
        var frame = CreateFrame("[99,\"msg-1\"]");

        await sut.HandleFrameAsync(frame);

        _transportMock.Verify(t => t.SendAsync(
            CLIENT_ID,
            Route,
            It.Is<byte[]>(b =>
                Encoding.UTF8.GetString(b).Contains("msg-1") &&
                Encoding.UTF8.GetString(b).Contains(OcppCallError.ErrorCodes.MessageTypeNotSupported)),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task HandleFrameAsync_ForUnsupportedMessageType_WhenProfileIgnoresUnknownTypes_LogsAndSendsNothing()
    {
        var (sut, _) = CreateSut(CreateProfile(replyToUnknownMessageType: false));

        await sut.HandleFrameAsync(CreateFrame("[99,\"msg-1\"]"));

        _transportMock.Verify(t => t.SendAsync(
            It.IsAny<string>(),
            It.IsAny<ChargerRoute>(),
            It.IsAny<byte[]>(),
            It.IsAny<CancellationToken>()), Times.Never);
        _loggerMock.Verify(l => l.Log(
            LogLevel.Warning,
            It.IsAny<EventId>(),
            It.Is<It.IsAnyType>((v, _) => v.ToString()!.Contains("[99")),
            It.IsAny<Exception>(),
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
    }

    [Theory]
    [InlineData("[2,\"msg-1\",\"Heartbeat\"]")]
    [InlineData("[2,\"msg-1\",\"Heartbeat\",{]")]
    [InlineData("[2,\"msg-1\",42,{}]")]
    public async Task HandleFrameAsync_ForCallWithReadableIdAndInvalidBody_SendsFormatViolation(string payload)
    {
        var (sut, _) = CreateSut();

        await sut.HandleFrameAsync(CreateFrame(payload));

        _transportMock.Verify(t => t.SendAsync(
            CLIENT_ID,
            Route,
            It.Is<byte[]>(b =>
                Encoding.UTF8.GetString(b).Contains("msg-1") &&
                Encoding.UTF8.GetString(b).Contains("FormatViolation")),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task HandleFrameAsync_ForCallWithReadableIdAndInvalidBody_UsesProfileFormatViolationSpelling()
    {
        var (sut, _) = CreateSut(CreateProfile(formatViolation: "FormationViolation"));

        await sut.HandleFrameAsync(CreateFrame("[2,\"msg-1\",\"Heartbeat\",{]"));

        _transportMock.Verify(t => t.SendAsync(
            CLIENT_ID,
            Route,
            It.Is<byte[]>(b => Encoding.UTF8.GetString(b).Contains("\"FormationViolation\"")),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("[2,42,\"Heartbeat\",{}]")]
    [InlineData("[2")]
    [InlineData("not json")]
    public async Task HandleFrameAsync_ForInvalidCallWithoutReadableId_LogsAndDrops(string payload)
    {
        var (sut, _) = CreateSut();

        await sut.HandleFrameAsync(CreateFrame(payload));

        _transportMock.Verify(t => t.SendAsync(
            It.IsAny<string>(),
            It.IsAny<ChargerRoute>(),
            It.IsAny<byte[]>(),
            It.IsAny<CancellationToken>()), Times.Never);
        _loggerMock.Verify(l => l.Log(
            LogLevel.Error,
            It.IsAny<EventId>(),
            It.IsAny<It.IsAnyType>(),
            It.IsAny<Exception>(),
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.AtLeastOnce);
    }

    [Theory]
    [InlineData("[3,\"msg-1\"]")]
    [InlineData("[4,\"msg-1\",\"GenericError\"]")]
    [InlineData("[3,\"msg-1\",{]")]
    public async Task HandleFrameAsync_ForInvalidReply_LogsAndDoesNotAnswer(string payload)
    {
        var (sut, _) = CreateSut();

        await sut.HandleFrameAsync(CreateFrame(payload));

        _transportMock.Verify(t => t.SendAsync(
            It.IsAny<string>(),
            It.IsAny<ChargerRoute>(),
            It.IsAny<byte[]>(),
            It.IsAny<CancellationToken>()), Times.Never);
        _commandsFactoryMock.Verify(f => f.GetCommand(It.IsAny<string>()), Times.Never);
        _executionServiceMock.Verify(s => s.SetExecutionResult(It.IsAny<string>(), It.IsAny<ExecutionResult>()), Times.Never);
        _loggerMock.Verify(l => l.Log(
            LogLevel.Error,
            It.IsAny<EventId>(),
            It.IsAny<It.IsAnyType>(),
            It.IsAny<Exception>(),
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.AtLeastOnce);
    }

    // ----------------------------------------------------------------
    // Outbound reply
    // ----------------------------------------------------------------

    [Fact]
    public async Task HandleFrameAsync_ForCallResultWithoutTableEntry_DoesNotInvokeAnyCommand()
    {
        var (sut, _) = CreateSut();
        var frame = CreateFrame("[3,\"Unknown-msg-id\",{}]");

        await sut.HandleFrameAsync(frame);

        _commandsFactoryMock.Verify(f => f.GetCommand(It.IsAny<string>()), Times.Never);
        _executionServiceMock.Verify(s => s.SetExecutionResult(It.IsAny<string>(), It.IsAny<ExecutionResult>()), Times.Never);
    }

    [Fact]
    public async Task HandleFrameAsync_ForCallErrorWithoutTableEntry_DoesNotInvokeAnyCommand()
    {
        var (sut, _) = CreateSut();
        var frame = CreateFrame("[4,\"Whatever-abc123\",\"GenericError\",\"x\",{}]");

        await sut.HandleFrameAsync(frame);

        _commandsFactoryMock.Verify(f => f.GetCommand(It.IsAny<string>()), Times.Never);
        _executionServiceMock.Verify(s => s.SetExecutionResult(It.IsAny<string>(), It.IsAny<ExecutionResult>()), Times.Never);
    }

    [Fact]
    public async Task HandleFrameAsync_ForCallResultForUnimplementedCommand_WritesNotImplementedFailedRow()
    {
        _commandsFactoryMock.Setup(f => f.GetCommand(It.IsAny<string>())).Returns((IOcppChargerCommand?)null);

        var (sut, table) = CreateSut();
        await table.Add("Whatever-abc123", "MysteryCommand");

        await sut.HandleFrameAsync(CreateFrame("[3,\"Whatever-abc123\",{}]"));

        _commandsFactoryMock.Verify(f => f.GetCommand("MysteryCommand"), Times.Once);
        _executionServiceMock.Verify(s => s.SetExecutionResult(
            CLIENT_ID,
            It.Is<ExecutionResult>(r =>
                r.MessageId == "Whatever-abc123" &&
                r.ActionName == "MysteryCommand" &&
                r.Error &&
                r.ErrorMessage == "Action MysteryCommand is not implemented on our end.")), Times.Once);
        Assert.False(await table.Contains("Whatever-abc123"));
    }

    [Fact]
    public async Task HandleFrameAsync_ForCallResult_PassesClientIdentifierToCommandAndWritesOutcome()
    {
        var fakeCommand = new FakeCommand("Reset")
        {
            Outcome = new ExecutionOutcome(true, "Rejected (GenericError: nope)"),
        };
        _commandsFactoryMock.Setup(f => f.GetCommand("Reset")).Returns(fakeCommand);

        var (sut, table) = CreateSut();
        await table.Add("Reset-audit-3", "Reset");

        await sut.HandleFrameAsync(CreateFrame("[3,\"Reset-audit-3\",{\"status\":\"Accepted\"}]"));

        Assert.Equal(1, fakeCommand.HandleResponseCallCount);
        Assert.Equal(CLIENT_ID, fakeCommand.LastClientIdentifier);
        _executionServiceMock.Verify(s => s.SetExecutionResult(
            CLIENT_ID,
            new ExecutionResult("Reset-audit-3", "Reset", true, "Rejected (GenericError: nope)")), Times.Once);
        Assert.False(await table.Contains("Reset-audit-3"));
    }

    [Fact]
    public async Task HandleFrameAsync_WhenCommandThrows_WritesFailedRow()
    {
        var fakeCommand = new FakeCommand("Reset")
        {
            ThrowOnHandle = new InvalidOperationException("boom"),
        };
        _commandsFactoryMock.Setup(f => f.GetCommand("Reset")).Returns(fakeCommand);

        var (sut, table) = CreateSut();
        await table.Add("Reset-throw", "Reset");

        await sut.HandleFrameAsync(CreateFrame("[3,\"Reset-throw\",{\"status\":\"Accepted\"}]"));

        Assert.Equal(1, fakeCommand.HandleResponseCallCount);
        _executionServiceMock.Verify(s => s.SetExecutionResult(
            CLIENT_ID,
            new ExecutionResult("Reset-throw", "Reset", true, "Error while handling charger response.")), Times.Once);
        Assert.False(await table.Contains("Reset-throw"));
    }

    [Fact]
    public async Task HandleFrameAsync_ForCallError_NotifiesCommandAndWritesFailedRow()
    {
        var fakeCommand = new FakeCommand("Reset");
        _commandsFactoryMock.Setup(f => f.GetCommand("Reset")).Returns(fakeCommand);

        var (sut, table) = CreateSut();
        await table.Add("Reset-audit-4", "Reset");

        await sut.HandleFrameAsync(CreateFrame("[4,\"Reset-audit-4\",\"GenericError\",\"charger said no\",{}]"));

        _commandsFactoryMock.Verify(f => f.GetCommand("Reset"), Times.Once);
        Assert.Equal(0, fakeCommand.HandleResponseCallCount);
        Assert.Equal(1, fakeCommand.HandleErrorCallCount);
        _executionServiceMock.Verify(s => s.SetExecutionResult(
            CLIENT_ID,
            new ExecutionResult("Reset-audit-4", "Reset", true, "charger said no")), Times.Once);
        Assert.False(await table.Contains("Reset-audit-4"));
    }

    [Fact]
    public async Task KeepTheContentOfATruncatedErrorReplyOutOfTheLog()
    {
        const string secret = "0123456789abcdef0123456789abcdef01234567";
        var (sut, _) = CreateSut();

        await sut.HandleFrameAsync(CreateFrame($$"""[4,"msg-1","GenericError","Cannot set {{secret}}"""));

        _loggerMock.Verify(
            l => l.Log(
                It.IsAny<LogLevel>(),
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((value, _) => value.ToString()!.Contains(secret)),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Never);
        _loggerMock.Verify(
            l => l.Log(
                LogLevel.Error,
                It.IsAny<EventId>(),
                It.IsAny<It.IsAnyType>(),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact]
    public async Task StoreAndLogOnlyTheErrorCodeForAChangeConfigurationCallError()
    {
        const string secret = "0123456789abcdef0123456789abcdef01234567";
        var fakeCommand = new FakeCommand("ChangeConfiguration") { HidesErrorText = true };
        _commandsFactoryMock.Setup(f => f.GetCommand("ChangeConfiguration")).Returns(fakeCommand);

        var (sut, table) = CreateSut();
        await table.Add("ChangeConfiguration-secret", "ChangeConfiguration");

        await sut.HandleFrameAsync(CreateFrame(
            $$"""[4,"ChangeConfiguration-secret","GenericError","Cannot set AuthorizationKey {{secret}}",{"key":"{{secret}}"}]"""));

        Assert.Equal(1, fakeCommand.HandleErrorCallCount);
        _executionServiceMock.Verify(s => s.SetExecutionResult(
            CLIENT_ID,
            It.Is<ExecutionResult>(r =>
                r.MessageId == "ChangeConfiguration-secret" &&
                r.ActionName == "ChangeConfiguration" &&
                r.Error &&
                r.ErrorMessage == "GenericError")), Times.Once);
        _loggerMock.Verify(
            l => l.Log(
                It.IsAny<LogLevel>(),
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((value, _) => value.ToString()!.Contains(secret)),
                It.IsAny<Exception?>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Never);
    }

    [Fact]
    public async Task HandleFrameAsync_ForCallErrorWithNoRoute_DoesNotWriteToRouteTableAndClosesAuditRow()
    {
        _routeTableMock
            .Setup(l => l.GetAsync(CLIENT_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync((ChargerRoute?)null);

        var (sut, table) = CreateSut();
        await table.Add("Reset-no-location", "Reset");

        await sut.HandleFrameAsync(CreateFrame("[4,\"Reset-no-location\",\"GenericError\",\"disconnected\",{}]"));

        _routeTableMock.Verify(
            r => r.RegisterAsync(It.IsAny<string>(), It.IsAny<ChargerRoute>(), It.IsAny<CancellationToken>()), Times.Never);
        _routeTableMock.Verify(
            r => r.RefreshAsync(It.IsAny<string>(), It.IsAny<ChargerRoute>(), It.IsAny<CancellationToken>()), Times.Never);
        _routeTableMock.Verify(
            r => r.UnregisterAsync(It.IsAny<string>(), It.IsAny<ChargerRoute>(), It.IsAny<CancellationToken>()), Times.Never);
        _executionServiceMock.Verify(s => s.SetExecutionResult(
            CLIENT_ID,
            new ExecutionResult("Reset-no-location", "Reset", true, "disconnected")), Times.Once);
        Assert.False(await table.Contains("Reset-no-location"));
    }

    [Fact]
    public async Task HandleFrameAsync_ForSyntheticTimeoutCallError_ClosesAuditRowWithDescription()
    {
        var (sut, table) = CreateSut();
        await table.Add("Reset-timeout", "Reset");

        await sut.HandleFrameAsync(CreateFrame("[4,\"Reset-timeout\",\"GenericError\",\"Timed out\",{}]"));

        _executionServiceMock.Verify(s => s.SetExecutionResult(
            CLIENT_ID,
            new ExecutionResult("Reset-timeout", "Reset", true, "Timed out")), Times.Once);
        Assert.False(await table.Contains("Reset-timeout"));
    }

    // ----------------------------------------------------------------
    // Submit
    // ----------------------------------------------------------------

    [Fact]
    public async Task SubmitCallAsync_WhenConnected_RegistersRouteAndSends()
    {
        var (sut, table) = CreateSut();
        var request = new OcppCallRequest("Reset-1", "Reset", "{\"type\":\"Full\",\"evseId\":1}");

        await sut.SubmitCallAsync(CLIENT_ID, request);

        _executionServiceMock.Verify(
            s => s.RegisterExecution(CLIENT_ID, "Reset-1", "Reset"),
            Times.Once);
        Assert.Equal("Reset", await table.TryGetValue("Reset-1"));
        _transportMock.Verify(t => t.SendAsync(
            CLIENT_ID,
            Route,
            It.Is<byte[]>(b =>
                Encoding.UTF8.GetString(b).StartsWith("[2,\"Reset-1\",\"Reset\",") &&
                Encoding.UTF8.GetString(b).Contains("{\"type\":\"Full\",\"evseId\":1}")),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SubmitCallAsync_WhenNotConnected_ThrowsAndDoesNotRegister()
    {
        _routeTableMock
            .Setup(l => l.GetAsync(CLIENT_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync((ChargerRoute?)null);

        var (sut, _) = CreateSut();

        await Assert.ThrowsAsync<ChargerNotConnectedException>(
            () => sut.SubmitCallAsync(CLIENT_ID, new OcppCallRequest("Reset-1", "Reset", "{}")));

        _executionServiceMock.Verify(
            s => s.RegisterExecution(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()),
            Times.Never);
    }

    [Fact]
    public async Task SubmitCallAsync_WhenRouteProtocolDiffers_FailsExecutionAndDoesNotSend()
    {
        var otherProtocol = new ChargerRoute(ROUTING_KEY, CONNECTION_ID, "ocpp1.6");
        _routeTableMock
            .Setup(l => l.GetAsync(CLIENT_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(otherProtocol);
        var request = new OcppCallRequest("Reset-1", "Reset", "{}");
        var (sut, table) = CreateSut();

        var exception = await Assert.ThrowsAsync<OcppProtocolNotSupportedException>(
            () => sut.SubmitCallAsync(CLIENT_ID, request));

        Assert.Equal("ocpp1.6", exception.Protocol);
        Assert.Contains("ocpp1.6", exception.Message);
        Assert.Contains(PROTOCOL, exception.Message);
        _executionServiceMock.Verify(
            s => s.RegisterExecution(CLIENT_ID, "Reset-1", "Reset"),
            Times.Once);
        _executionServiceMock.Verify(s => s.SetExecutionResult(
            CLIENT_ID,
            It.Is<ExecutionResult>(r =>
                r.MessageId == "Reset-1" &&
                r.ActionName == "Reset" &&
                r.Error &&
                r.ErrorMessage == exception.Message)), Times.Once);
        Assert.False(await table.Contains("Reset-1"));
        _transportMock.Verify(t => t.SendAsync(
            It.IsAny<string>(),
            It.IsAny<ChargerRoute>(),
            It.IsAny<byte[]>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SubmitCallAsync_WhenSendFails_SettlesFailureRemovesRouteAndRethrows()
    {
        _transportMock
            .Setup(t => t.SendAsync(It.IsAny<string>(), It.IsAny<ChargerRoute>(), It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("wire down"));
        var request = new OcppCallRequest("Reset-1", "Reset", "{}");

        var (sut, table) = CreateSut();

        await Assert.ThrowsAsync<InvalidOperationException>(() => sut.SubmitCallAsync(CLIENT_ID, request));

        _executionServiceMock.Verify(s => s.SetExecutionResult(
            CLIENT_ID,
            It.Is<ExecutionResult>(r =>
                r.MessageId == "Reset-1" &&
                r.ActionName == "Reset" &&
                r.Error &&
                r.ErrorMessage == "Error contacting charging station")), Times.Once);
        Assert.False(await table.Contains("Reset-1"));
    }

    [Fact]
    public async Task SubmitCallAsync_WhenRoutingAddFails_SettlesFailureRemovesRouteAndRethrows()
    {
        var request = new OcppCallRequest("Reset-1", "Reset", "{}");
        var (sut, table) = CreateSut();
        table.ThrowOnAdd = new InvalidOperationException("table down");

        await Assert.ThrowsAsync<InvalidOperationException>(() => sut.SubmitCallAsync(CLIENT_ID, request));

        _executionServiceMock.Verify(s => s.SetExecutionResult(
            CLIENT_ID,
            It.Is<ExecutionResult>(r =>
                r.MessageId == "Reset-1" &&
                r.ActionName == "Reset" &&
                r.Error &&
                r.ErrorMessage == "Error contacting charging station")), Times.Once);
        Assert.False(await table.Contains("Reset-1"));
        _transportMock.Verify(t => t.SendAsync(
            It.IsAny<string>(), It.IsAny<ChargerRoute>(), It.IsAny<byte[]>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ----------------------------------------------------------------
    // Disconnect
    // ----------------------------------------------------------------

    [Fact]
    public async Task HandleFrameAsync_ForHeartbeatAfterDisconnectAndReconnectWithoutNewBoot_IsAccepted()
    {
        var options = new DbContextOptionsBuilder<MedinillaOcppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        await using var context = new TestDbContext(options);
        context.Add(new DbChargingStation
        {
            Id = Guid.NewGuid(),
            ClientIdentifier = CLIENT_ID,
            Model = "Model",
            Vendor = "Vendor",
            LatestBootNotificationReason = "PowerUp",
            RegistrationStatus = RegistrationStatus.Accepted,
        });
        await context.SaveChangesAsync();
        var routerServices = new RouterServices(NullLogger<RouterServices>.Instance, context);
        var fakeAction = new FakeAction
        {
            ActionName = KNOWN_ACTION,
            ResultToReturn = new RpcResult { Result = new OcppCallResult("msg-1", "{}") },
        };
        _actionsFactoryMock.Setup(f => f.GetAction(KNOWN_ACTION)).Returns(fakeAction);
        var table = new FakeRoutingTable();
        var router = new OcppCallRouter(
            _loggerMock.Object,
            CreateProfile(),
            routerServices,
            _actionsFactoryMock.Object,
            _commandsFactoryMock.Object,
            table,
            _executionServiceMock.Object,
            _transportMock.Object,
            _routeTableMock.Object);

        await router.HandleDisconnectAsync(CLIENT_ID, CONNECTION_ID);
        await router.HandleFrameAsync(CreateFrame(BuildCall("msg-1", KNOWN_ACTION, "{}")));

        Assert.Equal(1, fakeAction.ExecuteCallCount);
        _transportMock.Verify(t => t.SendAsync(
            CLIENT_ID,
            Route,
            It.Is<byte[]>(b => Encoding.UTF8.GetString(b) == "[3,\"msg-1\",{}]"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    // ----------------------------------------------------------------
    // Helpers
    // ----------------------------------------------------------------

    private static IngressFrame CreateFrame(
        string payload,
        string routingKey = ROUTING_KEY,
        string connectionId = CONNECTION_ID) =>
        new(CLIENT_ID, connectionId, routingKey, Encoding.UTF8.GetBytes(payload));

    private static string BuildCall(string messageId, string action, string payload) =>
        $"[2,\"{messageId}\",\"{action}\",{payload}]";

    private sealed class FakeAction : IOcppAction
    {
        public string ActionName { get; set; } = "";
        public RpcResult? ResultToReturn { get; set; }
        public Exception? ThrowOnExecute { get; set; }
        public int ExecuteCallCount { get; private set; }

        public Task<RpcResult> Execute(OcppCallRequest call, string clientIdentifier)
        {
            ExecuteCallCount++;
            if (ThrowOnExecute is not null) throw ThrowOnExecute;
            return Task.FromResult(ResultToReturn ?? new RpcResult());
        }
    }

    private sealed class FakeCommand : IOcppChargerCommand
    {
        public FakeCommand(string action) => Action = action;

        public string Action { get; }
        public ExecutionOutcome Outcome { get; set; } = new(false, null);
        public Exception? ThrowOnHandle { get; set; }
        public string? LastResponsePayload { get; private set; }
        public string? LastClientIdentifier { get; private set; }
        public int HandleResponseCallCount { get; private set; }
        public bool HidesErrorText { get; init; }

        public int HandleErrorCallCount { get; private set; }

        public Task<ExecutionOutcome> HandleResponse(string clientIdentifier, OcppCallResult result)
        {
            HandleResponseCallCount++;
            LastClientIdentifier = clientIdentifier;
            LastResponsePayload = result.Payload;
            if (ThrowOnHandle is not null) throw ThrowOnHandle;
            return Task.FromResult(Outcome);
        }

        public Task HandleError(string clientIdentifier, OcppCallError error)
        {
            HandleErrorCallCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class TestErrorVocabulary(
        string formatViolation,
        string occurrenceConstraintViolation) : IOcppErrorVocabulary
    {
        public string FormatViolation { get; } = formatViolation;
        public string OccurrenceConstraintViolation { get; } = occurrenceConstraintViolation;
    }

    private sealed class TestDbContext(DbContextOptions<MedinillaOcppDbContext> options)
        : MedinillaOcppDbContext(options, [])
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<AuthorizationDetails>().Ignore(details => details.AuthBlob);
        }
    }

    private sealed class FakeRoutingTable : BaseOcppRoutingTable
    {
        private readonly Dictionary<string, string> _entries = new();

        public Exception? ThrowOnAdd { get; set; }
        public Exception? ThrowOnRemove { get; set; }

        public override Task Add(string messageId, string value)
        {
            if (ThrowOnAdd is not null) throw ThrowOnAdd;
            _entries[messageId] = value;
            return Task.CompletedTask;
        }

        public override Task Remove(string messageId)
        {
            if (ThrowOnRemove is not null) throw ThrowOnRemove;
            _entries.Remove(messageId);
            return Task.CompletedTask;
        }

        public override Task<string?> TryGetValue(string messageId)
        {
            _entries.TryGetValue(messageId, out var value);
            return Task.FromResult(value);
        }

        public Task<bool> Contains(string messageId) => Task.FromResult(_entries.ContainsKey(messageId));
    }
}
