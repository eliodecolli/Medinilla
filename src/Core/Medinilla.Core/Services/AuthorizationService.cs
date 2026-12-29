using Medinilla.Core.Authorization;
using Medinilla.Core.DataAccess.Exceptions;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.DataAccess.Relational.Models.Authorization;
using Microsoft.Extensions.Logging;

namespace Medinilla.Core.Services;

public sealed class AuthorizationService(
    MedinillaOcppDbContext context,
    ILogger<AuthorizationService> logger,
    AuthorizationAlgorithmFactory authorizationAlgorithmFactory) : IAuthorizationService
{
    public async Task<AuthorizationDecision> ProcessAuthorization(
        string clientIdentifier,
        string? token)
    {
        logger.LogInformation($"Processing Authorize request from {clientIdentifier}");

        try
        {
            var chargingStation = await context.GetChargingStation(clientIdentifier);
            var status = TokenAuthorizationStatus.Accepted;
            DateTime? tokenExpiry = null;

            try
            {
                var tokenEntity = token is null
                    ? null
                    : chargingStation.IdTokens.FindByToken(token);
                tokenExpiry = tokenEntity?.ExpiryDate;

                if (token is not null && tokenEntity is null)
                {
                    status = TokenAuthorizationStatus.Unknown;
                    logger.LogInformation($"{clientIdentifier}: Unknown token {token}.");
                }
                else
                {
                    var authContext = AuthUtils.GenerateAuthContext(chargingStation, null, tokenEntity);
                    status = await authorizationAlgorithmFactory.RunAuthorization(authContext);

                    if (status != TokenAuthorizationStatus.Accepted)
                    {
                        logger.LogInformation(
                            $"{clientIdentifier}: Failed Authorization for token {token}: {status}.");
                    }
                }
            }
            catch (OcppAuthorizationException ex)
            {
                logger.LogError($"{clientIdentifier}: Error during authorization: {ex.Message}");
                return AuthorizationDecision.AuthorizationError(ex.Message);
            }

            return AuthorizationDecision.Completed(status, tokenExpiry);
        }
        catch (AggregateRootNotFoundException)
        {
            return AuthorizationDecision.ChargingStationNotFound();
        }
    }
}
