using System.Text.Json;
using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Enums;
using Medinilla.Core.DataAccess.Relational.Models;
using Medinilla.Core.DataAccess.Relational.Models.Authorization;
using Medinilla.Core.Exceptions;
using Medinilla.Core.Ocpp16.Services;
using Medinilla.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Medinilla.Core.Ocpp16.Tests;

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
    [InlineData(2)]
    public async Task SendRemoteStartTransactionMatchingTheOnePointSixSchema(int? connectorId)
    {
        var tokenText = new string('A', 20);
        var token = new IssuedToken(
            tokenText,
            IdTokenType.Central,
            new DateTime(2026, 1, 2, 15, 0, 0, DateTimeKind.Utc));
        CaptureSubmission();

        await _operations.StartAsync(new ChargerStartRequest(
            ClientIdentifier,
            EvseId: null,
            ConnectorId: connectorId,
            RemoteStartId: 42,
            token,
            MessageId: "msg-start"));

        Assert.NotNull(_submitted);
        Assert.Equal(OcppActionNames.RemoteStartTransaction, _submitted.Action);
        Assert.Equal("msg-start", _submitted.MessageId);
        var root = RequestSchemaAssertions.AssertMatches(
            "RemoteStartTransaction",
            _submitted.Payload);
        Assert.Equal(tokenText, root.GetProperty("idTag").GetString());
        Assert.Equal(20, root.GetProperty("idTag").GetString()!.Length);
        Assert.False(root.TryGetProperty("remoteStartId", out _));
        Assert.False(root.TryGetProperty("evseId", out _));
        if (connectorId is null)
        {
            Assert.False(root.TryGetProperty("connectorId", out _));
        }
        else
        {
            Assert.Equal(connectorId.Value, root.GetProperty("connectorId").GetInt32());
        }
    }

    [Fact]
    public async Task SendAGeneratedCentralTokenOfTwentyCharactersAsTheIdTag()
    {
        var token = await GenerateCentralTokenAsync();
        CaptureSubmission();

        await _operations.StartAsync(new ChargerStartRequest(
            ClientIdentifier,
            EvseId: null,
            ConnectorId: null,
            RemoteStartId: 42,
            token,
            MessageId: "msg-start"));

        Assert.NotNull(_submitted);
        var root = RequestSchemaAssertions.AssertMatches(
            "RemoteStartTransaction",
            _submitted.Payload);
        Assert.Equal(token.Token, root.GetProperty("idTag").GetString());
        Assert.Equal(20, root.GetProperty("idTag").GetString()!.Length);
    }

    [Theory]
    [InlineData(1, null, "evse_id")]
    [InlineData(null, 0, "connector_id")]
    [InlineData(null, -2, "connector_id")]
    public void RejectInvalidStartArgumentsInThePreTokenCheck(
        int? evseId,
        int? connectorId,
        string expectedArgument)
    {
        var exception = Assert.Throws<InvalidChargerCommandException>(() => _operations.CheckStart(new ChargerStartCommand(
            ClientIdentifier,
            evseId,
            connectorId,
            RemoteStartId: 42,
            Guid.NewGuid(),
            DurationSeconds: 3600,
            MessageId: "msg-start")));

        Assert.Contains(expectedArgument, exception.Message);
        Assert.Contains(OcppProtocols.Ocpp16, exception.Message);
        Assert.Null(_submitted);
    }

    [Fact]
    public async Task SendRemoteStopTransactionMatchingTheOnePointSixSchema()
    {
        CaptureSubmission();

        await _operations.StopAsync(new ChargerStopRequest(ClientIdentifier, "42", "msg-stop"));

        Assert.NotNull(_submitted);
        Assert.Equal(OcppActionNames.RemoteStopTransaction, _submitted.Action);
        Assert.Equal("msg-stop", _submitted.MessageId);
        var root = RequestSchemaAssertions.AssertMatches(
            "RemoteStopTransaction",
            _submitted.Payload);
        Assert.Equal(JsonValueKind.Number, root.GetProperty("transactionId").ValueKind);
        Assert.Equal(42, root.GetProperty("transactionId").GetInt32());
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("2147483648")]
    public async Task RejectInvalidTransactionIdsForOnePointSixStop(string transactionId)
    {
        var exception = await Assert.ThrowsAsync<InvalidChargerCommandException>(
            () => _operations.StopAsync(new ChargerStopRequest(
                ClientIdentifier,
                transactionId,
                "msg-stop")));

        Assert.Contains("transaction_id", exception.Message);
        Assert.Contains(OcppProtocols.Ocpp16, exception.Message);
        Assert.Null(_submitted);
    }

    [Theory]
    [InlineData(ChargerResetMode.Graceful, "Soft")]
    [InlineData(ChargerResetMode.Forced, "Hard")]
    public async Task SendResetMatchingTheOnePointSixSchema(ChargerResetMode mode, string expectedType)
    {
        CaptureSubmission();

        await _operations.ResetAsync(new ChargerResetRequest(
            ClientIdentifier,
            mode,
            EvseId: null,
            "msg-reset"));

        Assert.NotNull(_submitted);
        Assert.Equal(OcppActionNames.Reset, _submitted.Action);
        Assert.Equal("msg-reset", _submitted.MessageId);
        var root = RequestSchemaAssertions.AssertMatches("Reset", _submitted.Payload);
        Assert.Equal(expectedType, root.GetProperty("type").GetString());
        Assert.False(root.TryGetProperty("evseId", out _));
    }

    [Fact]
    public async Task RejectWhenIdleResetForOnePointSix()
    {
        var exception = await Assert.ThrowsAsync<InvalidChargerCommandException>(
            () => _operations.ResetAsync(new ChargerResetRequest(
                ClientIdentifier,
                ChargerResetMode.WhenIdle,
                EvseId: null,
                "msg-reset")));

        Assert.Contains("type", exception.Message);
        Assert.Contains(OcppProtocols.Ocpp16, exception.Message);
        Assert.Null(_submitted);
    }

    [Fact]
    public async Task RejectResetWithAnEvseIdForOnePointSix()
    {
        var exception = await Assert.ThrowsAsync<InvalidChargerCommandException>(
            () => _operations.ResetAsync(new ChargerResetRequest(
                ClientIdentifier,
                ChargerResetMode.Graceful,
                EvseId: 2,
                "msg-reset")));

        Assert.Contains("evse_id", exception.Message);
        Assert.Contains(OcppProtocols.Ocpp16, exception.Message);
        Assert.Null(_submitted);
    }

    private static async Task<IssuedToken> GenerateCentralTokenAsync()
    {
        var options = new DbContextOptionsBuilder<MedinillaOcppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        await using var context = new TestDbContext(options);
        var station = new ChargingStation
        {
            Id = Guid.NewGuid(),
            ClientIdentifier = ClientIdentifier,
            Model = "Test model",
            Vendor = "Test vendor",
            LatestBootNotificationReason = "PowerUp",
        };
        var user = new AuthorizationUser
        {
            Id = Guid.NewGuid(),
            DisplayName = "Test driver",
            IsActive = true,
            ChargingStation = station,
            Tokens = new List<Medinilla.Core.DataAccess.Relational.Models.Authorization.IdToken>(),
        };
        station.AuthorizationUsers.Add(user);
        context.Add(station);
        await context.SaveChangesAsync();

        var service = new IdTokenService(
            NullLogger<IdTokenService>.Instance,
            context);
        return await service.GenerateCentralToken(
            ClientIdentifier,
            user.Id,
            3600,
            "msg-start");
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

    private sealed class TestDbContext(DbContextOptions<MedinillaOcppDbContext> options)
        : MedinillaOcppDbContext(options, [])
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<AuthorizationDetails>().Ignore(details => details.AuthBlob);
        }
    }
}
