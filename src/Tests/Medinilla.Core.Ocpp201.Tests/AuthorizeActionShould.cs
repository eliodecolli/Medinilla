using System.Text.Json;
using Medinilla.Core.Authorization;
using Medinilla.Core.Ocpp201.Actions.Ocpp201;
using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;
using Medinilla.Core.Services;
using Medinilla.Core.Abstractions;
using Medinilla.Core.Abstractions.WAMP;
using Moq;

namespace Medinilla.Core.Ocpp201.Tests;

public class AuthorizeActionShould
{
    private readonly Mock<IAuthorizationService> _service = new();

    [Fact]
    public async Task WrapACompletedOutcomeInACallResult()
    {
        var expiry = new DateTime(2030, 1, 2, 15, 0, 0, DateTimeKind.Utc);
        _service.Setup(s => s.ProcessAuthorization("station-1", "token-1"))
            .ReturnsAsync(AuthorizationDecision.Completed(TokenAuthorizationStatus.Accepted, expiry));

        var result = await CreateAction().Execute(CreateCall(), "station-1");

        Assert.Null(result.Error);
        Assert.NotNull(result.Result);
        var payload = JsonSerializer.Deserialize<AuthorizeResponse>(
            result.Result.Payload!, OcppPayloadSerializer.PayloadJsonOptions)!;
        Assert.Equal(AuthorizeStatus.Accepted, payload.IdTokenInfo.Status);
        Assert.Equal(AuthorizeCertificateStatus.NoCertificateAvailable, payload.CertificateStatus);
        Assert.Equal(expiry, payload.IdTokenInfo.CacheExpiryDateTime);
        Assert.Contains("2030-01-02T15:00:00Z", result.Result.Payload);
    }

    [Fact]
    public async Task OmitCacheExpiryWhenTheDecisionHasNone()
    {
        _service.Setup(s => s.ProcessAuthorization("station-1", "token-1"))
            .ReturnsAsync(AuthorizationDecision.Completed(TokenAuthorizationStatus.Accepted));

        var result = await CreateAction().Execute(CreateCall(), "station-1");

        Assert.Null(result.Error);
        Assert.NotNull(result.Result);
        var payload = JsonSerializer.Deserialize<AuthorizeResponse>(
            result.Result.Payload!, OcppPayloadSerializer.PayloadJsonOptions)!;
        Assert.Null(payload.IdTokenInfo.CacheExpiryDateTime);
        Assert.DoesNotContain(
            "cacheExpiryDateTime",
            result.Result.Payload,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PreserveTheNotSupportedErrorForCertificateAuthorization()
    {
        var request = new AuthorizeRequest
        {
            IdToken = new IdToken { Token = "token-1", Type = IdTokenType.ISO14443 },
            Certificate = "certificate",
        };
        var call = new OcppCallRequest(
            "message-1",
            OcppActionNames.Authorize,
            OcppPayloadSerializer.SerializePayload(request));

        var result = await CreateAction().Execute(call, "station-1");

        Assert.Null(result.Result);
        Assert.NotNull(result.Error);
        Assert.Equal(OcppCallError.ErrorCodes.NotSupported, result.Error.ErrorCode);
        _service.Verify(s => s.ProcessAuthorization(It.IsAny<string>(), It.IsAny<string?>()), Times.Never);
    }

    [Fact]
    public async Task PreserveKnownAuthorizationFailureAsAnInternalError()
    {
        _service.Setup(s => s.ProcessAuthorization("station-1", It.IsAny<string?>()))
            .ReturnsAsync(AuthorizationDecision.AuthorizationError("authorization failed"));

        var result = await CreateAction().Execute(CreateCall(), "station-1");

        Assert.Null(result.Result);
        Assert.NotNull(result.Error);
        Assert.Equal(OcppCallError.ErrorCodes.InternalError, result.Error.ErrorCode);
        Assert.Contains("authorization failed", result.Error.ErrorDescription);
    }

    [Fact]
    public async Task PreserveTheMissingChargingStationError()
    {
        _service.Setup(s => s.ProcessAuthorization("station-1", It.IsAny<string?>()))
            .ReturnsAsync(AuthorizationDecision.ChargingStationNotFound());

        var result = await CreateAction().Execute(CreateCall(), "station-1");

        Assert.Null(result.Result);
        Assert.NotNull(result.Error);
        Assert.Equal(OcppCallError.ErrorCodes.InternalError, result.Error.ErrorCode);
        Assert.Contains("station-1", result.Error.ErrorDescription);
    }

    private AuthorizeAction CreateAction() => new(_service.Object);

    private static OcppCallRequest CreateCall()
    {
        var request = new AuthorizeRequest
        {
            IdToken = new IdToken { Token = "token-1", Type = IdTokenType.ISO14443 },
        };

        return new OcppCallRequest(
            "message-1",
            OcppActionNames.Authorize,
            OcppPayloadSerializer.SerializePayload(request));
    }
}
