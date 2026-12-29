using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.Exceptions;
using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;
using Medinilla.Core.Ocpp201.v1.Services;
using Medinilla.Core.Services;
using Moq;
using OcppIdToken = Medinilla.Core.Ocpp201.DataTypes.Contracts.Common.IdToken;
using OcppIdTokenType = Medinilla.Core.Ocpp201.DataTypes.Contracts.Common.IdTokenType;
using KernelIdTokenType = Medinilla.Core.DataAccess.Relational.Enums.IdTokenType;

namespace Medinilla.Core.Ocpp201.Tests;

public class ChargerOperationsShould
{
    private const string ClientIdentifier = "station-1";
    private readonly Mock<IOcppCallRouter> _router = new(MockBehavior.Strict);
    private readonly ChargerOperations _operations;
    private OcppCallRequest? _submitted;

    public ChargerOperationsShould()
    {
        _operations = new ChargerOperations(_router.Object);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    public async Task SendTheSameRequestStartTransactionPayloadWithAndWithoutAnEvseId(int? evseId)
    {
        var token = new IssuedToken(
            "central-token",
            KernelIdTokenType.Central,
            new DateTime(2026, 1, 2, 15, 0, 0, DateTimeKind.Utc));
        CaptureSubmission();
        var request = new ChargerStartRequest(
            ClientIdentifier,
            evseId,
            ConnectorId: null,
            RemoteStartId: 42,
            token,
            MessageId: "msg-start");

        await _operations.StartAsync(request);

        Assert.NotNull(_submitted);
        Assert.Equal(OcppActionNames.RequestStartTransaction, _submitted.Action);
        Assert.Equal("msg-start", _submitted.MessageId);
        var expected = new RequestStartTransactionRequest
        {
            EvseId = evseId,
            RemoteStartId = 42,
            IdToken = new OcppIdToken
            {
                Token = "central-token",
                Type = OcppIdTokenType.Central,
            },
        };
        Assert.Equal(OcppPayloadSerializer.SerializePayload(expected), _submitted.Payload);
    }

    [Fact]
    public async Task SendTheSameRequestStopTransactionPayload()
    {
        CaptureSubmission();

        await _operations.StopAsync(new ChargerStopRequest(ClientIdentifier, "tx-1", "msg-stop"));

        Assert.NotNull(_submitted);
        Assert.Equal(OcppActionNames.RequestStopTransaction, _submitted.Action);
        Assert.Equal("msg-stop", _submitted.MessageId);
        var expected = new RequestStopTransactionRequest { TransactionId = "tx-1" };
        Assert.Equal(OcppPayloadSerializer.SerializePayload(expected), _submitted.Payload);
    }

    [Theory]
    [InlineData(ChargerResetMode.Graceful, ResetEnum.Immediate, null)]
    [InlineData(ChargerResetMode.Graceful, ResetEnum.Immediate, 2)]
    [InlineData(ChargerResetMode.WhenIdle, ResetEnum.OnIdle, null)]
    [InlineData(ChargerResetMode.WhenIdle, ResetEnum.OnIdle, 2)]
    public async Task SendTheSameResetPayloadForEachModeWithAndWithoutAnEvseId(
        ChargerResetMode mode,
        ResetEnum expectedType,
        int? evseId)
    {
        CaptureSubmission();

        await _operations.ResetAsync(new ChargerResetRequest(ClientIdentifier, mode, evseId, "msg-reset"));

        Assert.NotNull(_submitted);
        Assert.Equal(OcppActionNames.Reset, _submitted.Action);
        Assert.Equal("msg-reset", _submitted.MessageId);
        var expected = new ResetRequest { Type = expectedType, EvseId = evseId };
        Assert.Equal(OcppPayloadSerializer.SerializePayload(expected), _submitted.Payload);
    }

    [Fact]
    public void RejectConnectorIdInThePreTokenCheck()
    {
        var exception = Assert.Throws<InvalidChargerCommandException>(() => _operations.CheckStart(new ChargerStartCommand(
            ClientIdentifier,
            EvseId: 1,
            ConnectorId: 2,
            RemoteStartId: 42,
            Guid.NewGuid(),
            DurationSeconds: 3600,
            MessageId: "msg-start")));

        Assert.Contains("connector_id", exception.Message);
        Assert.Contains(OcppProtocols.Ocpp201, exception.Message);
        Assert.Null(_submitted);
    }

    [Fact]
    public async Task RejectForcedReset()
    {
        var exception = await Assert.ThrowsAsync<InvalidChargerCommandException>(
            () => _operations.ResetAsync(new ChargerResetRequest(
                ClientIdentifier,
                ChargerResetMode.Forced,
                EvseId: 2,
                "msg-reset")));

        Assert.Contains("type", exception.Message);
        Assert.Contains(OcppProtocols.Ocpp201, exception.Message);
        Assert.Null(_submitted);
    }

    private void CaptureSubmission()
    {
        _router.Setup(r => r.SubmitCallAsync(
                ClientIdentifier,
                It.IsAny<OcppCallRequest>(),
                It.IsAny<CancellationToken>()))
            .Callback<string, OcppCallRequest, CancellationToken>((_, call, _) => _submitted = call)
            .Returns(Task.CompletedTask);
    }
}
