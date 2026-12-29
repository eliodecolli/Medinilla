using Medinilla.Core.Authorization;
using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;
using Medinilla.Core.Services;
using Medinilla.Core.Abstractions.WAMP;
using Medinilla.Core.Routing;

namespace Medinilla.Core.Ocpp201.Actions.Ocpp201;

public sealed class AuthorizeAction(IAuthorizationService service) : IOcppAction
{
    public string ActionName => OcppActionNames.Authorize;

    public async Task<RpcResult> Execute(OcppCallRequest call, string clientIdentifier)
    {
        var request = call.As<AuthorizeRequest>();
        if (request.ISO15118CertificateHashData is not null || request.Certificate is not null)
        {
            return new RpcResult()
            {
                Error = call.CreateErrorResult<AuthorizeResponse>(OcppCallError.ErrorCodes.NotSupported,
                    "Medinilla does not support ISO15118 authorization yet.")
            };
        }

        var outcome = await service.ProcessAuthorization(clientIdentifier, request.IdToken?.Token);

        return outcome.Status switch
        {
            AuthorizationProcessingStatus.Completed => new RpcResult()
            {
                Result = call.CreateResult(GenerateResponse(outcome)),
            },
            AuthorizationProcessingStatus.ChargingStationNotFound => new RpcResult()
            {
                Error = call.CreateErrorResult<AuthorizeResponse>(OcppCallError.ErrorCodes.InternalError,
                    $"Specified client identifier {clientIdentifier} was not found.")
            },
            AuthorizationProcessingStatus.AuthorizationError => new RpcResult()
            {
                Error = call.CreateErrorResult<AuthorizeResponse>(
                    OcppCallError.ErrorCodes.InternalError,
                    outcome.ErrorMessage ?? string.Empty)
            },
            _ => throw new InvalidOperationException($"Unhandled authorization outcome {outcome.Status}.")
        };
    }

    private static AuthorizeResponse GenerateResponse(AuthorizationDecision decision)
    {
        return new AuthorizeResponse
        {
            IdTokenInfo = new IdTokenInfo
            {
                Status = decision.TokenStatus!.Value.ToString(),
                CacheExpiryDateTime = AsUtc(decision.CacheExpiryDateTime),
            },
            CertificateStatus = AuthorizeCertificateStatus.NoCertificateAvailable,
        };
    }

    private static DateTime? AsUtc(DateTime? value) => value?.Kind switch
    {
        null => null,
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.Value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value.Value, DateTimeKind.Utc),
    };
}
