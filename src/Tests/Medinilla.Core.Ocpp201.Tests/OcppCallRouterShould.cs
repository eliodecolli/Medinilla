using Medinilla.Core.Ocpp201.Actions;
using Medinilla.Core.Ocpp201.Commands;
using Medinilla.Core.Ocpp201.Interfaces;
using Medinilla.Core.Abstractions.Sequencing;
using Medinilla.Core.Ocpp201.Interfaces.Services;
using Medinilla.Core.Ocpp201.v1;
using Medinilla.Core.Ocpp201.v1.Exceptions;
using Medinilla.Core.Ocpp201.DataTypes.Core;
using Medinilla.Core.Abstractions.WAMP;
using Microsoft.Extensions.Logging;
using Moq;
using System.Text;
using Xunit.Abstractions;

namespace Medinilla.Core.Ocpp201.Tests;

public class OcppCallRouterShould
{
    private readonly ITestOutputHelper _testOutputHelper;

    private readonly Mock<ILogger<OcppCallRouter>> _loggerMock = new();
    private readonly Mock<IOcppActionsFactory> _actionsFactoryMock = new();
    private readonly Mock<IOcppChargerCommandFactory> _commandsFactoryMock = new();
    private readonly Mock<IRouterServices> _routerServicesMock = new();
    private readonly Mock<IChargingStationBootingService> _bootingServiceMock = new();
    private readonly Mock<ICommandExecutionService> _executionServiceMock = new();
    private readonly Mock<IOcppCallSequencer> _sequencerMock = new();
    private readonly Mock<IChargerTransport> _transportMock = new();
    private readonly Mock<IChargerLocationStore> _locationStoreMock = new();

    private const string CLIENT_ID = "TEST-CHARGER-001";
    private const string CONNECTION_ID = "connection-1";
    private const string ROUTING_KEY = "reply-queue";
    private const long CONNECTED_AT = 1730000000123L;
    private const string KNOWN_ACTION = "Heartbeat";
    private const string UNKNOWN_ACTION = "MysteryAction";

    public OcppCallRouterShould(ITestOutputHelper testOutputHelper)
    {
        _testOutputHelper = testOutputHelper;

        _routerServicesMock
            .Setup(s => s.ValidateChargingStationAvailability(CLIENT_ID))
            .ReturnsAsync(true);

        _bootingServiceMock
            .Setup(s => s.DisconnectClient(It.IsAny<string>()))
            .Returns(Task.CompletedTask);

        _sequencerMock
            .Setup(s => s.TryActivateInboundAsync(It.IsAny<string>(), It.IsAny<ActiveCall>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        _sequencerMock
            .Setup(s => s.ReleaseAsync(It.IsAny<CallDirection>(), It.IsAny<string>(), It.IsAny<ActiveCall>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        _sequencerMock
            .Setup(s => s.GetActiveAsync(It.IsAny<CallDirection>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ActiveCall?)null);

        _locationStoreMock
            .Setup(l => l.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChargerConnection(ROUTING_KEY, CONNECTION_ID, CONNECTED_AT));

        _locationStoreMock
            .Setup(l => l.ObserveAsync(It.IsAny<string>(), It.IsAny<ChargerConnection>(), It.IsAny<CancellationToken>(), It.IsAny<bool>()))
            .ReturnsAsync(LocationUpdate.Refreshed);

        _locationStoreMock
            .Setup(l => l.TryRemoveAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        _transportMock
            .Setup(t => t.SendAsync(It.IsAny<string>(), It.IsAny<ChargerConnection>(), It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
    }

    private (OcppCallRouter Router, FakeRoutingTable Table) CreateSut()
    {
        var table = new FakeRoutingTable();
        var router = new OcppCallRouter(
            _loggerMock.Object,
            _routerServicesMock.Object,
            _bootingServiceMock.Object,
            _actionsFactoryMock.Object,
            _commandsFactoryMock.Object,
            table,
            _executionServiceMock.Object,
            _sequencerMock.Object,
            _transportMock.Object,
            _locationStoreMock.Object);
        return (router, table);
    }

    // ----------------------------------------------------------------
    // HandleFrameAsync — inbound CALL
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
            new ChargerConnection(ROUTING_KEY, CONNECTION_ID, CONNECTED_AT),
            It.Is<byte[]>(b => Encoding.UTF8.GetString(b) == "[3,\"msg-1\",{}]"),
            It.IsAny<CancellationToken>()), Times.Once);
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
            new ChargerConnection(ROUTING_KEY, CONNECTION_ID, CONNECTED_AT),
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
            new ChargerConnection(ROUTING_KEY, CONNECTION_ID, CONNECTED_AT),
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
            new ChargerConnection(ROUTING_KEY, CONNECTION_ID, CONNECTED_AT),
            It.Is<byte[]>(b => Encoding.UTF8.GetString(b).Contains(OcppCallError.ErrorCodes.InternalError)),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    // ----------------------------------------------------------------
    // HandleFrameAsync — outbound reply
    // ----------------------------------------------------------------

    [Fact]
    public async Task HandleFrameAsync_ForCallResultForUnimplementedCommand_WritesNotImplementedFailedRow()
    {
        _commandsFactoryMock.Setup(f => f.GetCommand(It.IsAny<string>())).Returns((IOcppChargerCommand?)null);
        _sequencerMock
            .Setup(s => s.GetActiveAsync(CallDirection.Outbound, CLIENT_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ActiveCall("Whatever-abc123", CONNECTION_ID));

        var (sut, table) = CreateSut();
        await table.Add("Whatever-abc123", "MysteryCommand");

        var frame = CreateFrame(BuildCallResult("Whatever-abc123", "{}"));

        await sut.HandleFrameAsync(frame);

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
    public async Task HandleFrameAsync_ForCallResultWithoutTableEntry_DoesNotInvokeAnyCommand()
    {
        _sequencerMock
            .Setup(s => s.GetActiveAsync(CallDirection.Outbound, CLIENT_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ActiveCall("Unknown-msg-id", CONNECTION_ID));

        var (sut, _) = CreateSut();
        var frame = CreateFrame(BuildCallResult("Unknown-msg-id", "{}"));

        await sut.HandleFrameAsync(frame);

        _commandsFactoryMock.Verify(f => f.GetCommand(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task HandleFrameAsync_ForCallErrorWithoutTableEntry_DoesNotInvokeAnyCommand()
    {
        _sequencerMock
            .Setup(s => s.GetActiveAsync(CallDirection.Outbound, CLIENT_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ActiveCall("Whatever-abc123", CONNECTION_ID));

        var (sut, _) = CreateSut();
        var frame = CreateFrame(BuildCallError("Whatever-abc123", "GenericError", "x", "{}"));

        await sut.HandleFrameAsync(frame);

        _commandsFactoryMock.Verify(f => f.GetCommand(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task HandleFrameAsync_ForCallResult_PassesClientIdentifierToCommandAndWritesOutcome()
    {
        var fakeCommand = new FakeCommand("Reset")
        {
            Outcome = new ExecutionOutcome(true, "Rejected (GenericError: nope)"),
        };
        _commandsFactoryMock.Setup(f => f.GetCommand("Reset")).Returns(fakeCommand);
        _sequencerMock
            .Setup(s => s.GetActiveAsync(CallDirection.Outbound, CLIENT_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ActiveCall("Reset-audit-3", CONNECTION_ID));

        var (sut, table) = CreateSut();
        await table.Add("Reset-audit-3", "Reset");

        var frame = CreateFrame(BuildCallResult("Reset-audit-3", "{\"status\":\"Accepted\"}"));

        await sut.HandleFrameAsync(frame);

        Assert.Equal(1, fakeCommand.HandleResponseCallCount);
        Assert.Equal(CLIENT_ID, fakeCommand.LastClientIdentifier);
        _executionServiceMock.Verify(s => s.SetExecutionResult(
            CLIENT_ID,
            new ExecutionResult("Reset-audit-3", "Reset", true, "Rejected (GenericError: nope)")), Times.Once);
    }

    [Fact]
    public async Task HandleFrameAsync_ForCallError_WritesFailedRowWithoutLookingUpCommand()
    {
        var fakeCommand = new FakeCommand("Reset");
        _commandsFactoryMock.Setup(f => f.GetCommand("Reset")).Returns(fakeCommand);
        _sequencerMock
            .Setup(s => s.GetActiveAsync(CallDirection.Outbound, CLIENT_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ActiveCall("Reset-audit-4", CONNECTION_ID));

        var (sut, table) = CreateSut();
        await table.Add("Reset-audit-4", "Reset");

        var frame = CreateFrame(BuildCallError("Reset-audit-4", "GenericError", "charger said no", "{}"));

        await sut.HandleFrameAsync(frame);

        _commandsFactoryMock.Verify(f => f.GetCommand(It.IsAny<string>()), Times.Never);
        Assert.Equal(0, fakeCommand.HandleResponseCallCount);
        _executionServiceMock.Verify(s => s.SetExecutionResult(
            CLIENT_ID,
            new ExecutionResult("Reset-audit-4", "Reset", true, "charger said no")), Times.Once);
        Assert.False(await table.Contains("Reset-audit-4"));
    }

    // ----------------------------------------------------------------
    // HandleFrameAsync — inbound CALL
    // ----------------------------------------------------------------

    [Fact]
    public async Task HandleFrameAsync_ForInboundCall_ActivatesExecutesSendsAndReleases()
    {
        var fakeAction = new FakeAction
        {
            ActionName = KNOWN_ACTION,
            ResultToReturn = new RpcResult
            {
                Result = new OcppCallResult("msg-1", "{\"ok\":true}"),
                ReturnToCS = true,
            },
        };
        _actionsFactoryMock.Setup(f => f.GetAction(KNOWN_ACTION)).Returns(fakeAction);

        var (sut, _) = CreateSut();
        var frame = CreateFrame(BuildCall("msg-1", KNOWN_ACTION, "{}"));

        await sut.HandleFrameAsync(frame);

        _sequencerMock.Verify(s => s.TryActivateInboundAsync(
            CLIENT_ID,
            new ActiveCall("msg-1", CONNECTION_ID),
            It.IsAny<CancellationToken>()), Times.Once);

        Assert.Equal(1, fakeAction.ExecuteCallCount);

        _transportMock.Verify(t => t.SendAsync(
            CLIENT_ID,
            new ChargerConnection(ROUTING_KEY, CONNECTION_ID, CONNECTED_AT),
            It.Is<byte[]>(b => Encoding.UTF8.GetString(b) == "[3,\"msg-1\",{\"ok\":true}]"),
            It.IsAny<CancellationToken>()), Times.Once);

        _sequencerMock.Verify(s => s.ReleaseAsync(
            CallDirection.Inbound,
            CLIENT_ID,
            new ActiveCall("msg-1", CONNECTION_ID),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task HandleFrameAsync_ForDuplicateInboundCall_SendsGenericErrorWithoutExecuting()
    {
        _sequencerMock
            .Setup(s => s.TryActivateInboundAsync(It.IsAny<string>(), It.IsAny<ActiveCall>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var (sut, _) = CreateSut();
        var frame = CreateFrame(BuildCall("msg-dup", KNOWN_ACTION, "{}"));

        await sut.HandleFrameAsync(frame);

        _actionsFactoryMock.Verify(f => f.GetAction(It.IsAny<string>()), Times.Never);

        _transportMock.Verify(t => t.SendAsync(
            CLIENT_ID,
            new ChargerConnection(ROUTING_KEY, CONNECTION_ID, CONNECTED_AT),
            It.Is<byte[]>(b =>
                Encoding.UTF8.GetString(b).Contains("msg-dup") &&
                Encoding.UTF8.GetString(b).Contains(OcppCallError.ErrorCodes.GenericError)),
            It.IsAny<CancellationToken>()), Times.Once);

        _sequencerMock.Verify(s => s.ReleaseAsync(
            It.IsAny<CallDirection>(),
            It.IsAny<string>(),
            It.IsAny<ActiveCall>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task HandleFrameAsync_WhenInboundReplySendThrows_DoesNotReleaseActiveKey()
    {
        _actionsFactoryMock.Setup(f => f.GetAction(KNOWN_ACTION)).Returns(new FakeAction
        {
            ActionName = KNOWN_ACTION,
            ResultToReturn = new RpcResult { Result = new OcppCallResult("msg-1", "{}") },
        });
        _transportMock
            .Setup(t => t.SendAsync(It.IsAny<string>(), It.IsAny<ChargerConnection>(), It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("wire down"));

        var (sut, _) = CreateSut();
        var frame = CreateFrame(BuildCall("msg-1", KNOWN_ACTION, "{}"));

        await sut.HandleFrameAsync(frame);

        _sequencerMock.Verify(s => s.ReleaseAsync(
            It.IsAny<CallDirection>(),
            It.IsAny<string>(),
            It.IsAny<ActiveCall>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task HandleFrameAsync_ForMalformedFrame_DoesNotTouchSequencer()
    {
        var (sut, _) = CreateSut();
        var frame = CreateFrame("[2,\"broken");

        await sut.HandleFrameAsync(frame);

        _sequencerMock.Verify(s => s.TryActivateInboundAsync(
            It.IsAny<string>(), It.IsAny<ActiveCall>(), It.IsAny<CancellationToken>()), Times.Never);
        _transportMock.Verify(t => t.SendAsync(
            It.IsAny<string>(), It.IsAny<ChargerConnection>(), It.IsAny<byte[]>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task HandleFrameAsync_ForUnknownMessageType_SendsMessageTypeNotSupported()
    {
        var (sut, _) = CreateSut();
        var frame = CreateFrame("[99,\"msg-1\"]");

        await sut.HandleFrameAsync(frame);

        _sequencerMock.Verify(s => s.TryActivateInboundAsync(
            It.IsAny<string>(), It.IsAny<ActiveCall>(), It.IsAny<CancellationToken>()), Times.Never);

        _transportMock.Verify(t => t.SendAsync(
            CLIENT_ID,
            new ChargerConnection(ROUTING_KEY, CONNECTION_ID, CONNECTED_AT),
            It.Is<byte[]>(b =>
                Encoding.UTF8.GetString(b).Contains("msg-1") &&
                Encoding.UTF8.GetString(b).Contains(OcppCallError.ErrorCodes.MessageTypeNotSupported)),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    // ----------------------------------------------------------------
    // HandleFrameAsync — outbound reply
    // ----------------------------------------------------------------

    [Fact]
    public async Task HandleFrameAsync_ForMatchingCallResult_DispatchesCommandWritesOutcomeAndReleases()
    {
        var fakeCommand = new FakeCommand("Reset")
        {
            Outcome = new ExecutionOutcome(false, "Accepted"),
        };
        _commandsFactoryMock.Setup(f => f.GetCommand("Reset")).Returns(fakeCommand);
        _sequencerMock
            .Setup(s => s.GetActiveAsync(CallDirection.Outbound, CLIENT_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ActiveCall("Reset-1", CONNECTION_ID));

        var (sut, table) = CreateSut();
        await table.Add("Reset-1", "Reset");

        var frame = CreateFrame(BuildCallResult("Reset-1", "{\"status\":\"Accepted\"}"));

        await sut.HandleFrameAsync(frame);

        Assert.Equal(1, fakeCommand.HandleResponseCallCount);
        Assert.Equal("{\"status\":\"Accepted\"}", fakeCommand.LastResponsePayload);
        _executionServiceMock.Verify(s => s.SetExecutionResult(
            CLIENT_ID,
            new ExecutionResult("Reset-1", "Reset", false, "Accepted")), Times.Once);
        Assert.False(await table.Contains("Reset-1"));

        _sequencerMock.Verify(s => s.ReleaseAsync(
            CallDirection.Outbound,
            CLIENT_ID,
            new ActiveCall("Reset-1", CONNECTION_ID),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task HandleFrameAsync_WhenCommandThrows_WritesFailedRowAndReleasesOutboundSlot()
    {
        var fakeCommand = new FakeCommand("Reset")
        {
            ThrowOnHandle = new InvalidOperationException("boom"),
        };
        _commandsFactoryMock.Setup(f => f.GetCommand("Reset")).Returns(fakeCommand);
        _sequencerMock
            .Setup(s => s.GetActiveAsync(CallDirection.Outbound, CLIENT_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ActiveCall("Reset-throw", CONNECTION_ID));

        var (sut, table) = CreateSut();
        await table.Add("Reset-throw", "Reset");

        var frame = CreateFrame(BuildCallResult("Reset-throw", "{\"status\":\"Accepted\"}"));

        await sut.HandleFrameAsync(frame);

        Assert.Equal(1, fakeCommand.HandleResponseCallCount);
        _executionServiceMock.Verify(s => s.SetExecutionResult(
            CLIENT_ID,
            new ExecutionResult("Reset-throw", "Reset", true, "Error while handling charger response.")), Times.Once);
        Assert.False(await table.Contains("Reset-throw"));

        _sequencerMock.Verify(s => s.ReleaseAsync(
            CallDirection.Outbound,
            CLIENT_ID,
            new ActiveCall("Reset-throw", CONNECTION_ID),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task HandleFrameAsync_ForMatchingCallError_WritesFailedRowWithoutLookingUpCommandAndReleases()
    {
        var fakeCommand = new FakeCommand("Reset");
        _commandsFactoryMock.Setup(f => f.GetCommand("Reset")).Returns(fakeCommand);
        _sequencerMock
            .Setup(s => s.GetActiveAsync(CallDirection.Outbound, CLIENT_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ActiveCall("Reset-1", CONNECTION_ID));

        var (sut, table) = CreateSut();
        await table.Add("Reset-1", "Reset");

        var frame = CreateFrame(BuildCallError("Reset-1", "GenericError", "nope", "{}"));

        await sut.HandleFrameAsync(frame);

        _commandsFactoryMock.Verify(f => f.GetCommand(It.IsAny<string>()), Times.Never);
        Assert.Equal(0, fakeCommand.HandleResponseCallCount);
        _executionServiceMock.Verify(s => s.SetExecutionResult(
            CLIENT_ID,
            new ExecutionResult("Reset-1", "Reset", true, "nope")), Times.Once);
        Assert.False(await table.Contains("Reset-1"));

        _sequencerMock.Verify(s => s.ReleaseAsync(
            CallDirection.Outbound,
            CLIENT_ID,
            new ActiveCall("Reset-1", CONNECTION_ID),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task HandleFrameAsync_ForReplyOnWrongConnection_DropsWithoutDispatchingOrReleasing()
    {
        _sequencerMock
            .Setup(s => s.GetActiveAsync(CallDirection.Outbound, CLIENT_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ActiveCall("Reset-1", "another-connection"));

        var (sut, table) = CreateSut();
        await table.Add("Reset-1", "Reset");

        var frame = CreateFrame(BuildCallResult("Reset-1", "{\"status\":\"Accepted\"}"));

        await sut.HandleFrameAsync(frame);

        _commandsFactoryMock.Verify(f => f.GetCommand(It.IsAny<string>()), Times.Never);
        Assert.True(await table.Contains("Reset-1"));

        _sequencerMock.Verify(s => s.ReleaseAsync(
            It.IsAny<CallDirection>(),
            It.IsAny<string>(),
            It.IsAny<ActiveCall>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task HandleFrameAsync_ForReplyWithNoActiveCall_DropsWithoutDispatchingOrReleasing()
    {
        var (sut, table) = CreateSut();
        await table.Add("Reset-1", "Reset");

        var frame = CreateFrame(BuildCallResult("Reset-1", "{\"status\":\"Accepted\"}"));

        await sut.HandleFrameAsync(frame);

        _commandsFactoryMock.Verify(f => f.GetCommand(It.IsAny<string>()), Times.Never);
        Assert.True(await table.Contains("Reset-1"));

        _sequencerMock.Verify(s => s.ReleaseAsync(
            It.IsAny<CallDirection>(),
            It.IsAny<string>(),
            It.IsAny<ActiveCall>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    // ----------------------------------------------------------------
    // SubmitCallAsync
    // ----------------------------------------------------------------

    [Fact]
    public async Task SubmitCallAsync_WhenConnected_RegistersExecutionAndEnqueuesOutboundCall()
    {
        var (sut, table) = CreateSut();
        var request = new OcppCallRequest("Reset-1", "Reset", "{\"type\":\"Full\"}");

        await sut.SubmitCallAsync(CLIENT_ID, request);

        _executionServiceMock.Verify(
            s => s.RegisterExecution(CLIENT_ID, "Reset-1", "Reset"),
            Times.Once);

        _sequencerMock.Verify(s => s.EnqueueOutboundAsync(
            CLIENT_ID,
            It.Is<OutboundCall>(c =>
                c.MessageId == "Reset-1" &&
                c.Action == "Reset" &&
                Encoding.UTF8.GetString(c.Payload).StartsWith("[2,\"Reset-1\"")),
            It.IsAny<CancellationToken>()), Times.Once);

        Assert.Null(await table.TryGetValue("Reset-1"));
    }

    [Fact]
    public async Task SubmitCallAsync_WhenNotConnected_ThrowsAndDoesNotEnqueue()
    {
        _locationStoreMock
            .Setup(l => l.GetAsync(CLIENT_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync((ChargerConnection?)null);

        var (sut, _) = CreateSut();

        await Assert.ThrowsAsync<ChargerNotConnectedException>(
            () => sut.SubmitCallAsync(CLIENT_ID, new OcppCallRequest("Reset-1", "Reset", "{}")));

        _executionServiceMock.Verify(
            s => s.RegisterExecution(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()),
            Times.Never);
        _sequencerMock.Verify(
            s => s.EnqueueOutboundAsync(It.IsAny<string>(), It.IsAny<OutboundCall>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task SubmitCallAsync_PreservesPayloadInWireFrame()
    {
        var (sut, _) = CreateSut();
        const string payload = "{\"type\":\"Full\",\"evseId\":1}";
        var request = new OcppCallRequest("Reset-xyz", "Reset", payload);

        byte[]? enqueuedPayload = null;
        _sequencerMock
            .Setup(s => s.EnqueueOutboundAsync(CLIENT_ID, It.IsAny<OutboundCall>(), It.IsAny<CancellationToken>()))
            .Callback<string, OutboundCall, CancellationToken>((_, call, _) => enqueuedPayload = call.Payload)
            .Returns(Task.CompletedTask);

        await sut.SubmitCallAsync(CLIENT_ID, request);

        Assert.NotNull(enqueuedPayload);
        Assert.Contains(payload, Encoding.UTF8.GetString(enqueuedPayload!));
    }

    [Fact]
    public async Task SubmitCallAsync_ThenDispatchReady_ThenCallResult_DispatchesToCommand()
    {
        var fakeCommand = new FakeCommand("Reset");
        _commandsFactoryMock.Setup(f => f.GetCommand("Reset")).Returns(fakeCommand);
        var request = new OcppCallRequest("Reset-1", "Reset", "{}");
        _sequencerMock
            .Setup(s => s.TryClaimNextOutboundAsync(CLIENT_ID, CONNECTION_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new OutboundCall("Reset-1", "Reset", Encoding.UTF8.GetBytes(request.Serialize())));
        _sequencerMock
            .Setup(s => s.GetActiveAsync(CallDirection.Outbound, CLIENT_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ActiveCall("Reset-1", CONNECTION_ID));

        var (sut, _) = CreateSut();

        await sut.SubmitCallAsync(CLIENT_ID, request);
        await sut.DispatchReadyAsync(CLIENT_ID);
        await sut.HandleFrameAsync(CreateFrame(BuildCallResult("Reset-1", "{\"status\":\"Accepted\"}")));

        Assert.Equal(1, fakeCommand.HandleResponseCallCount);
        Assert.Equal("{\"status\":\"Accepted\"}", fakeCommand.LastResponsePayload);
    }

    [Fact]
    public async Task SubmitCallAsync_ThenDispatchReady_ThenCallError_WritesFailedRowWithoutLookingUpCommand()
    {
        var fakeCommand = new FakeCommand("Reset");
        _commandsFactoryMock.Setup(f => f.GetCommand("Reset")).Returns(fakeCommand);
        var request = new OcppCallRequest("Reset-2", "Reset", "{}");
        _sequencerMock
            .Setup(s => s.TryClaimNextOutboundAsync(CLIENT_ID, CONNECTION_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new OutboundCall("Reset-2", "Reset", Encoding.UTF8.GetBytes(request.Serialize())));
        _sequencerMock
            .Setup(s => s.GetActiveAsync(CallDirection.Outbound, CLIENT_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ActiveCall("Reset-2", CONNECTION_ID));

        var (sut, _) = CreateSut();

        await sut.SubmitCallAsync(CLIENT_ID, request);
        await sut.DispatchReadyAsync(CLIENT_ID);
        await sut.HandleFrameAsync(CreateFrame(BuildCallError("Reset-2", "GenericError", "nope", "{}")));

        _commandsFactoryMock.Verify(f => f.GetCommand(It.IsAny<string>()), Times.Never);
        Assert.Equal(0, fakeCommand.HandleResponseCallCount);
        _executionServiceMock.Verify(s => s.SetExecutionResult(
            CLIENT_ID,
            new ExecutionResult("Reset-2", "Reset", true, "nope")), Times.Once);
    }

    [Fact]
    public async Task SubmitCallAsync_WhenEnqueueThrows_SettlesExecutionAndRethrows()
    {
        _sequencerMock
            .Setup(s => s.EnqueueOutboundAsync(CLIENT_ID, It.IsAny<OutboundCall>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("redis down"));

        var (sut, _) = CreateSut();
        var request = new OcppCallRequest("Reset-3", "Reset", "{}");

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => sut.SubmitCallAsync(CLIENT_ID, request));

        _executionServiceMock.Verify(
            s => s.RegisterExecution(CLIENT_ID, "Reset-3", "Reset"),
            Times.Once);
        _executionServiceMock.Verify(
            s => s.SetExecutionResult(
                CLIENT_ID,
                It.Is<ExecutionResult>(r =>
                    r.MessageId == "Reset-3" &&
                    r.ActionName == "Reset" &&
                    r.Error &&
                    r.ErrorMessage == "Error contacting charging station")),
            Times.Once);
    }

    // ----------------------------------------------------------------
    // DispatchReadyAsync
    // ----------------------------------------------------------------

    [Fact]
    public async Task DispatchReadyAsync_WhenNotConnected_KeepsQueuedCall()
    {
        _locationStoreMock
            .Setup(l => l.GetAsync(CLIENT_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync((ChargerConnection?)null);

        var (sut, _) = CreateSut();

        await sut.DispatchReadyAsync(CLIENT_ID);

        _sequencerMock.Verify(s => s.TryClaimNextOutboundAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _transportMock.Verify(t => t.SendAsync(
            It.IsAny<string>(), It.IsAny<ChargerConnection>(), It.IsAny<byte[]>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DispatchReadyAsync_WhenNothingToClaim_DoesNotDispatch()
    {
        _sequencerMock
            .Setup(s => s.TryClaimNextOutboundAsync(CLIENT_ID, CONNECTION_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync((OutboundCall?)null);

        var (sut, table) = CreateSut();

        await sut.DispatchReadyAsync(CLIENT_ID);

        _transportMock.Verify(t => t.SendAsync(
            It.IsAny<string>(), It.IsAny<ChargerConnection>(), It.IsAny<byte[]>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.Null(await table.TryGetValue("Reset-1"));
    }

    [Fact]
    public async Task DispatchReadyAsync_WhenClaimed_RegistersRoutingAndSends()
    {
        var payload = Encoding.UTF8.GetBytes("[2,\"Reset-1\",\"Reset\",{}]");
        var call = new OutboundCall("Reset-1", "Reset", payload);
        _sequencerMock
            .Setup(s => s.TryClaimNextOutboundAsync(CLIENT_ID, CONNECTION_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(call);

        var (sut, table) = CreateSut();

        await sut.DispatchReadyAsync(CLIENT_ID);

        Assert.Equal("Reset", await table.TryGetValue("Reset-1"));
        _transportMock.Verify(t => t.SendAsync(
            CLIENT_ID,
            new ChargerConnection(ROUTING_KEY, CONNECTION_ID, CONNECTED_AT),
            payload,
            It.IsAny<CancellationToken>()), Times.Once);
        _sequencerMock.Verify(s => s.ReleaseAsync(
            It.IsAny<CallDirection>(), It.IsAny<string>(), It.IsAny<ActiveCall>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DispatchReadyAsync_WhenSendFails_SettlesExecutionRemovesRoutingAndReleases()
    {
        var payload = Encoding.UTF8.GetBytes("[2,\"Reset-1\",\"Reset\",{}]");
        var call = new OutboundCall("Reset-1", "Reset", payload);
        _sequencerMock
            .Setup(s => s.TryClaimNextOutboundAsync(CLIENT_ID, CONNECTION_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(call);
        _transportMock
            .Setup(t => t.SendAsync(It.IsAny<string>(), It.IsAny<ChargerConnection>(), It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("wire down"));

        var (sut, table) = CreateSut();

        await sut.DispatchReadyAsync(CLIENT_ID);

        _executionServiceMock.Verify(s => s.SetExecutionResult(
            CLIENT_ID,
            It.Is<ExecutionResult>(r =>
                r.MessageId == "Reset-1" &&
                r.ActionName == "Reset" &&
                r.Error &&
                r.ErrorMessage == "Error contacting charging station")), Times.Once);

        Assert.False(await table.Contains("Reset-1"));

        _sequencerMock.Verify(s => s.ReleaseAsync(
            CallDirection.Outbound,
            CLIENT_ID,
            new ActiveCall("Reset-1", CONNECTION_ID),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task DispatchReadyAsync_WhenRoutingAddFails_SettlesExecutionAndReleasesClaim()
    {
        var payload = Encoding.UTF8.GetBytes("[2,\"Reset-1\",\"Reset\",{}]");
        var call = new OutboundCall("Reset-1", "Reset", payload);
        _sequencerMock
            .Setup(s => s.TryClaimNextOutboundAsync(CLIENT_ID, CONNECTION_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(call);

        var (sut, table) = CreateSut();
        table.ThrowOnAdd = new InvalidOperationException("table down");

        await sut.DispatchReadyAsync(CLIENT_ID);

        _executionServiceMock.Verify(s => s.SetExecutionResult(
            CLIENT_ID,
            It.Is<ExecutionResult>(r =>
                r.MessageId == "Reset-1" &&
                r.ActionName == "Reset" &&
                r.Error &&
                r.ErrorMessage == "Error contacting charging station")), Times.Once);

        _transportMock.Verify(t => t.SendAsync(
            It.IsAny<string>(), It.IsAny<ChargerConnection>(), It.IsAny<byte[]>(), It.IsAny<CancellationToken>()), Times.Never);

        Assert.False(await table.Contains("Reset-1"));

        _sequencerMock.Verify(s => s.ReleaseAsync(
            CallDirection.Outbound,
            CLIENT_ID,
            new ActiveCall("Reset-1", CONNECTION_ID),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task DispatchReadyAsync_WhenCleanupFails_StillReleasesClaim()
    {
        var payload = Encoding.UTF8.GetBytes("[2,\"Reset-1\",\"Reset\",{}]");
        var call = new OutboundCall("Reset-1", "Reset", payload);
        _sequencerMock
            .Setup(s => s.TryClaimNextOutboundAsync(CLIENT_ID, CONNECTION_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(call);
        _transportMock
            .Setup(t => t.SendAsync(It.IsAny<string>(), It.IsAny<ChargerConnection>(), It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("wire down"));

        var (sut, table) = CreateSut();
        table.ThrowOnRemove = new InvalidOperationException("remove failed");

        await Assert.ThrowsAsync<InvalidOperationException>(() => sut.DispatchReadyAsync(CLIENT_ID));

        _executionServiceMock.Verify(s => s.SetExecutionResult(
            CLIENT_ID,
            It.Is<ExecutionResult>(r =>
                r.MessageId == "Reset-1" &&
                r.Error &&
                r.ErrorMessage == "Error contacting charging station")), Times.Once);

        _sequencerMock.Verify(s => s.ReleaseAsync(
            CallDirection.Outbound,
            CLIENT_ID,
            new ActiveCall("Reset-1", CONNECTION_ID),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    // ----------------------------------------------------------------
    // HandleConnectAsync / HandleDisconnectAsync
    // ----------------------------------------------------------------

    [Fact]
    public async Task HandleConnectAsync_WhenRefreshed_OnlySignalsReady()
    {
        var connection = new ChargerConnection(ROUTING_KEY, CONNECTION_ID, CONNECTED_AT);
        _locationStoreMock
            .Setup(l => l.ObserveAsync(CLIENT_ID, connection, It.IsAny<CancellationToken>(), true))
            .ReturnsAsync(LocationUpdate.Refreshed);

        var (sut, _) = CreateSut();

        await sut.HandleConnectAsync(CLIENT_ID, connection);

        _locationStoreMock.Verify(
            l => l.ObserveAsync(CLIENT_ID, connection, It.IsAny<CancellationToken>(), true), Times.Once);
        _sequencerMock.Verify(s => s.SignalReadyAsync(CLIENT_ID, It.IsAny<CancellationToken>()), Times.Once);
        _sequencerMock.Verify(s => s.ReleaseAsync(
            It.IsAny<CallDirection>(),
            It.IsAny<string>(),
            It.IsAny<ActiveCall>(),
            It.IsAny<CancellationToken>()), Times.Never);
        _executionServiceMock.Verify(s => s.SetExecutionResult(
            It.IsAny<string>(), It.IsAny<ExecutionResult>()), Times.Never);
    }

    [Fact]
    public async Task HandleConnectAsync_WhenStale_DoesNothing()
    {
        var connection = new ChargerConnection(ROUTING_KEY, CONNECTION_ID, CONNECTED_AT);
        _locationStoreMock
            .Setup(l => l.ObserveAsync(CLIENT_ID, connection, It.IsAny<CancellationToken>(), true))
            .ReturnsAsync(LocationUpdate.Stale);

        var (sut, _) = CreateSut();

        await sut.HandleConnectAsync(CLIENT_ID, connection);

        _sequencerMock.Verify(s => s.SignalReadyAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _sequencerMock.Verify(s => s.ReleaseAsync(
            It.IsAny<CallDirection>(),
            It.IsAny<string>(),
            It.IsAny<ActiveCall>(),
            It.IsAny<CancellationToken>()), Times.Never);
        _executionServiceMock.Verify(s => s.SetExecutionResult(
            It.IsAny<string>(), It.IsAny<ExecutionResult>()), Times.Never);
    }

    [Theory]
    [InlineData(LocationUpdate.Created)]
    [InlineData(LocationUpdate.Replaced)]
    public async Task HandleConnectAsync_WhenCreatedOrReplaced_ClearsAndSettlesOtherConnectionCallsThenSignals(
        LocationUpdate update)
    {
        var connection = new ChargerConnection(ROUTING_KEY, CONNECTION_ID, CONNECTED_AT);
        _locationStoreMock
            .Setup(l => l.ObserveAsync(CLIENT_ID, connection, It.IsAny<CancellationToken>(), true))
            .ReturnsAsync(update);
        _sequencerMock
            .Setup(s => s.GetActiveAsync(CallDirection.Inbound, CLIENT_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ActiveCall("in-1", "old-connection"));
        _sequencerMock
            .Setup(s => s.GetActiveAsync(CallDirection.Outbound, CLIENT_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ActiveCall("out-1", "old-connection"));

        var (sut, table) = CreateSut();
        await table.Add("out-1", "Reset");

        await sut.HandleConnectAsync(CLIENT_ID, connection);

        _sequencerMock.Verify(s => s.ReleaseAsync(
            CallDirection.Inbound,
            CLIENT_ID,
            new ActiveCall("in-1", "old-connection"),
            It.IsAny<CancellationToken>()), Times.Once);
        _sequencerMock.Verify(s => s.ReleaseAsync(
            CallDirection.Outbound,
            CLIENT_ID,
            new ActiveCall("out-1", "old-connection"),
            It.IsAny<CancellationToken>()), Times.Once);
        _executionServiceMock.Verify(s => s.SetExecutionResult(
            CLIENT_ID,
            It.Is<ExecutionResult>(r =>
                r.MessageId == "out-1" &&
                r.ActionName == "Reset" &&
                r.Error &&
                r.ErrorMessage == "Connection replaced")), Times.Once);
        Assert.False(await table.Contains("out-1"));
        _sequencerMock.Verify(s => s.SignalReadyAsync(CLIENT_ID, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(LocationUpdate.Created)]
    [InlineData(LocationUpdate.Replaced)]
    public async Task HandleFrameAsync_WhenObserveCreatesOrReplaces_RunsConnectHandlingThenProcessesFrame(
        LocationUpdate update)
    {
        var frameConnection = new ChargerConnection(ROUTING_KEY, CONNECTION_ID, CONNECTED_AT);
        _locationStoreMock
            .Setup(l => l.ObserveAsync(CLIENT_ID, frameConnection, It.IsAny<CancellationToken>()))
            .ReturnsAsync(update);
        _sequencerMock
            .Setup(s => s.GetActiveAsync(CallDirection.Outbound, CLIENT_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ActiveCall("out-1", "old-connection"));
        var fakeAction = new FakeAction
        {
            ActionName = KNOWN_ACTION,
            ResultToReturn = new RpcResult
            {
                Result = new OcppCallResult("msg-1", "{}"),
                ReturnToCS = true,
            },
        };
        _actionsFactoryMock.Setup(f => f.GetAction(KNOWN_ACTION)).Returns(fakeAction);

        var (sut, table) = CreateSut();
        await table.Add("out-1", "Reset");
        var frame = CreateFrame(BuildCall("msg-1", KNOWN_ACTION, "{}"));

        await sut.HandleFrameAsync(frame);

        _sequencerMock.Verify(s => s.ReleaseAsync(
            CallDirection.Outbound,
            CLIENT_ID,
            new ActiveCall("out-1", "old-connection"),
            It.IsAny<CancellationToken>()), Times.Once);
        _executionServiceMock.Verify(s => s.SetExecutionResult(
            CLIENT_ID,
            It.Is<ExecutionResult>(r =>
                r.MessageId == "out-1" &&
                r.ErrorMessage == "Connection replaced")), Times.Once);
        _sequencerMock.Verify(s => s.SignalReadyAsync(CLIENT_ID, It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(1, fakeAction.ExecuteCallCount);
        _transportMock.Verify(t => t.SendAsync(
            CLIENT_ID,
            frameConnection,
            It.Is<byte[]>(b => Encoding.UTF8.GetString(b) == "[3,\"msg-1\",{}]"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task HandleFrameAsync_WhenObserveIsStale_StillProcessesFrameToItsOwnConnection()
    {
        var frameConnection = new ChargerConnection("frame-routing", "frame-connection", 111);
        _locationStoreMock
            .Setup(l => l.ObserveAsync(CLIENT_ID, frameConnection, It.IsAny<CancellationToken>()))
            .ReturnsAsync(LocationUpdate.Stale);
        var fakeAction = new FakeAction
        {
            ActionName = KNOWN_ACTION,
            ResultToReturn = new RpcResult
            {
                Result = new OcppCallResult("msg-1", "{}"),
                ReturnToCS = true,
            },
        };
        _actionsFactoryMock.Setup(f => f.GetAction(KNOWN_ACTION)).Returns(fakeAction);

        var (sut, _) = CreateSut();
        var frame = new IngressFrame(
            CLIENT_ID,
            frameConnection.ConnectionId,
            frameConnection.RoutingKey,
            frameConnection.ConnectedAtUnixMs,
            Encoding.UTF8.GetBytes(BuildCall("msg-1", KNOWN_ACTION, "{}")));

        await sut.HandleFrameAsync(frame);

        Assert.Equal(1, fakeAction.ExecuteCallCount);
        _sequencerMock.Verify(s => s.SignalReadyAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _transportMock.Verify(t => t.SendAsync(
            CLIENT_ID,
            frameConnection,
            It.Is<byte[]>(b => Encoding.UTF8.GetString(b) == "[3,\"msg-1\",{}]"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task HandleDisconnectAsync_ReleasesMatchingKeysSettlesOutboundAndUnboots()
    {
        _sequencerMock
            .Setup(s => s.GetActiveAsync(CallDirection.Inbound, CLIENT_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ActiveCall("in-1", CONNECTION_ID));
        _sequencerMock
            .Setup(s => s.GetActiveAsync(CallDirection.Outbound, CLIENT_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ActiveCall("out-1", CONNECTION_ID));

        var (sut, table) = CreateSut();
        await table.Add("out-1", "Reset");

        await sut.HandleDisconnectAsync(CLIENT_ID, CONNECTION_ID);

        _sequencerMock.Verify(s => s.ReleaseAsync(
            CallDirection.Inbound,
            CLIENT_ID,
            new ActiveCall("in-1", CONNECTION_ID),
            It.IsAny<CancellationToken>()), Times.Once);
        _sequencerMock.Verify(s => s.ReleaseAsync(
            CallDirection.Outbound,
            CLIENT_ID,
            new ActiveCall("out-1", CONNECTION_ID),
            It.IsAny<CancellationToken>()), Times.Once);

        _executionServiceMock.Verify(s => s.SetExecutionResult(
            CLIENT_ID,
            It.Is<ExecutionResult>(r =>
                r.MessageId == "out-1" &&
                r.ActionName == "Reset" &&
                r.Error)), Times.Once);

        Assert.False(await table.Contains("out-1"));
        _bootingServiceMock.Verify(s => s.DisconnectClient(CLIENT_ID), Times.Once);
    }

    [Fact]
    public async Task HandleDisconnectAsync_WhenRemoveSucceeds_Unboots()
    {
        _locationStoreMock
            .Setup(l => l.TryRemoveAsync(CLIENT_ID, CONNECTION_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var (sut, _) = CreateSut();

        await sut.HandleDisconnectAsync(CLIENT_ID, CONNECTION_ID);

        _bootingServiceMock.Verify(s => s.DisconnectClient(CLIENT_ID), Times.Once);
    }

    [Fact]
    public async Task HandleDisconnectAsync_WhenRemoveFailsButNoRecordExists_Unboots()
    {
        _locationStoreMock
            .Setup(l => l.TryRemoveAsync(CLIENT_ID, CONNECTION_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        _locationStoreMock
            .Setup(l => l.GetAsync(CLIENT_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync((ChargerConnection?)null);

        var (sut, _) = CreateSut();

        await sut.HandleDisconnectAsync(CLIENT_ID, CONNECTION_ID);

        _bootingServiceMock.Verify(s => s.DisconnectClient(CLIENT_ID), Times.Once);
    }

    [Fact]
    public async Task HandleDisconnectAsync_WhenRemoveFailsAndAnotherConnectionExists_DoesNotUnboot()
    {
        _locationStoreMock
            .Setup(l => l.TryRemoveAsync(CLIENT_ID, CONNECTION_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        _locationStoreMock
            .Setup(l => l.GetAsync(CLIENT_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChargerConnection(ROUTING_KEY, "newer-connection", CONNECTED_AT));

        var (sut, _) = CreateSut();

        await sut.HandleDisconnectAsync(CLIENT_ID, CONNECTION_ID);

        _bootingServiceMock.Verify(s => s.DisconnectClient(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task HandleDisconnectAsync_ForStaleConnection_DoesNotReleaseOrUnboot()
    {
        _sequencerMock
            .Setup(s => s.GetActiveAsync(It.IsAny<CallDirection>(), CLIENT_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ActiveCall("newer", "newer-connection"));
        _locationStoreMock
            .Setup(l => l.TryRemoveAsync(CLIENT_ID, CONNECTION_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        _locationStoreMock
            .Setup(l => l.GetAsync(CLIENT_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChargerConnection(ROUTING_KEY, "newer-connection", CONNECTED_AT));

        var (sut, _) = CreateSut();

        await sut.HandleDisconnectAsync(CLIENT_ID, CONNECTION_ID);

        _sequencerMock.Verify(s => s.ReleaseAsync(
            It.IsAny<CallDirection>(),
            It.IsAny<string>(),
            It.IsAny<ActiveCall>(),
            It.IsAny<CancellationToken>()), Times.Never);
        _executionServiceMock.Verify(s => s.SetExecutionResult(
            It.IsAny<string>(), It.IsAny<ExecutionResult>()), Times.Never);
        _bootingServiceMock.Verify(s => s.DisconnectClient(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task HandleDisconnectAsync_WhenOutboundReleaseLosesRace_DoesNotSettleOrRemoveRouting()
    {
        _sequencerMock
            .Setup(s => s.GetActiveAsync(CallDirection.Outbound, CLIENT_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ActiveCall("out-1", CONNECTION_ID));
        _sequencerMock
            .Setup(s => s.ReleaseAsync(
                CallDirection.Outbound,
                CLIENT_ID,
                It.IsAny<ActiveCall>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var (sut, table) = CreateSut();
        await table.Add("out-1", "Reset");

        await sut.HandleDisconnectAsync(CLIENT_ID, CONNECTION_ID);

        _executionServiceMock.Verify(s => s.SetExecutionResult(
            It.IsAny<string>(), It.IsAny<ExecutionResult>()), Times.Never);
        Assert.True(await table.Contains("out-1"));
    }

    [Fact]
    public async Task SubmitCallAsync_UsesTheLocationStore()
    {
        var connection = new ChargerConnection("submit-routing", "submit-connection", 123);
        _locationStoreMock
            .Setup(l => l.GetAsync(CLIENT_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(connection);

        var (sut, _) = CreateSut();

        await sut.SubmitCallAsync(CLIENT_ID, new OcppCallRequest("Reset-1", "Reset", "{}"));

        _locationStoreMock.Verify(
            l => l.GetAsync(CLIENT_ID, It.IsAny<CancellationToken>()), Times.Once);
        _sequencerMock.Verify(s => s.EnqueueOutboundAsync(
            CLIENT_ID, It.IsAny<OutboundCall>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task DispatchReadyAsync_UsesTheLocationStoreConnectionForClaimAndSend()
    {
        var connection = new ChargerConnection("dispatch-routing", "dispatch-connection", 456);
        _locationStoreMock
            .Setup(l => l.GetAsync(CLIENT_ID, It.IsAny<CancellationToken>()))
            .ReturnsAsync(connection);
        var payload = Encoding.UTF8.GetBytes("[2,\"Reset-1\",\"Reset\",{}]");
        var call = new OutboundCall("Reset-1", "Reset", payload);
        _sequencerMock
            .Setup(s => s.TryClaimNextOutboundAsync(CLIENT_ID, connection.ConnectionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(call);

        var (sut, _) = CreateSut();

        await sut.DispatchReadyAsync(CLIENT_ID);

        _locationStoreMock.Verify(
            l => l.GetAsync(CLIENT_ID, It.IsAny<CancellationToken>()), Times.Once);
        _transportMock.Verify(t => t.SendAsync(
            CLIENT_ID, connection, payload, It.IsAny<CancellationToken>()), Times.Once);
    }

    // ----------------------------------------------------------------
    // Helpers — frame builders
    // ----------------------------------------------------------------

    private static IngressFrame CreateFrame(string payload) =>
        new(CLIENT_ID, CONNECTION_ID, ROUTING_KEY, CONNECTED_AT, Encoding.UTF8.GetBytes(payload));

    private static string BuildCall(string messageId, string action, string payload) =>
        $"[2,\"{messageId}\",\"{action}\",{payload}]";

    private static string BuildCallResult(string messageId, string payload) =>
        $"[3,\"{messageId}\",{payload}]";

    private static string BuildCallError(string messageId, string code, string description, string details) =>
        $"[4,\"{messageId}\",\"{code}\",\"{description}\",{details}]";

    // ----------------------------------------------------------------
    // Test doubles
    // ----------------------------------------------------------------

    private sealed class FakeAction : IOcppAction
    {
        public string ActionName { get; set; } = "";
        public RpcResult? ResultToReturn { get; set; }
        public Exception? ThrowOnExecute { get; set; }
        public OcppCallRequest? ExecutedCall { get; private set; }
        public string? ExecutedClientId { get; private set; }
        public int ExecuteCallCount { get; private set; }

        public Task<RpcResult> Execute(OcppCallRequest call, string clientIdentifier)
        {
            ExecuteCallCount++;
            ExecutedCall = call;
            ExecutedClientId = clientIdentifier;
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

        public Task<ExecutionOutcome> HandleResponse(string clientIdentifier, OcppCallResult result)
        {
            HandleResponseCallCount++;
            LastClientIdentifier = clientIdentifier;
            LastResponsePayload = result.Payload;
            if (ThrowOnHandle is not null) throw ThrowOnHandle;
            return Task.FromResult(Outcome);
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