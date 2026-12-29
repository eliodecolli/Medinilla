using Medinilla.Core.Ocpp201.Interfaces.Services;
using Medinilla.Core.Ocpp201.Logic.Authorization;
using Medinilla.Core.Ocpp201.DataAccess.Exceptions;
using Medinilla.Core.Ocpp201.DataAccess.Relational;
using Medinilla.Core.Ocpp201.DataAccess.Relational.Models.Authorization;
using Medinilla.Core.Ocpp201.DataTypes.Contracts;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;
using Microsoft.Extensions.Logging;

namespace Medinilla.Core.Ocpp201.v1.Services;

public sealed class AuthorizationService(
    MedinillaOcppDbContext context,
    ILogger<AuthorizationService> logger,
    AuthorizationAlgorithmFactory authorizationAlgorithmFactory) : IAuthorizationService
{
    public async Task<AuthorizationProcessingResult> ProcessAuthorization(
        string clientIdentifier,
        AuthorizeRequest request)
    {
        logger.LogInformation($"Processing Authorize request from {clientIdentifier}");

        if (request.ISO15118CertificateHashData is not null || request.Certificate is not null)
        {
            return AuthorizationProcessingResult.UnsupportedCertificate();
        }

        try
        {
            var chargingStation = await context.GetChargingStation(clientIdentifier);
            var status = AuthorizeStatus.Accepted;
            DateTime? tokenExpiry = null;

            try
            {
                var tokenEntity = request.IdToken is null
                    ? null
                    : chargingStation.IdTokens.FindByToken(request.IdToken.Token);
                tokenExpiry = tokenEntity?.ExpiryDate;

                if (request.IdToken is not null && tokenEntity is null)
                {
                    status = AuthorizeStatus.Unknown;
                    logger.LogInformation($"{clientIdentifier}: Unknown token {request.IdToken.Token}.");
                }
                else
                {
                    var authContext = AuthUtils.GenerateAuthContext(chargingStation, null, tokenEntity);
                    status = await authorizationAlgorithmFactory.RunAuthorization(authContext);

                    if (status != AuthorizeStatus.Accepted)
                    {
                        logger.LogInformation(
                            $"{clientIdentifier}: Failed Authorization for token {request.IdToken?.Token}: {status}.");
                    }
                }
            }
            catch (OcppAuthorizationException ex)
            {
                logger.LogError($"{clientIdentifier}: Error during authorization: {ex.Message}");
                return AuthorizationProcessingResult.AuthorizationError(ex.Message);
            }

            return AuthorizationProcessingResult.Completed(GenerateResponse(status, tokenExpiry));
        }
        catch (AggregateRootNotFoundException)
        {
            return AuthorizationProcessingResult.ChargingStationNotFound();
        }
    }

    private static AuthorizeResponse GenerateResponse(string status, DateTime? cacheExpiryDateTime)
    {
        return new AuthorizeResponse
        {
            IdTokenInfo = new IdTokenInfo
            {
                Status = status,
                CacheExpiryDateTime = AsUtc(cacheExpiryDateTime),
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
