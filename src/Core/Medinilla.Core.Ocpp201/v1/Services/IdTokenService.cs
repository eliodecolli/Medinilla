using System.Security.Cryptography;
using Medinilla.Core.Ocpp201.Interfaces.Services;
using Medinilla.Core.Ocpp201.v1.Exceptions;
using Medinilla.Core.Ocpp201.DataAccess.Exceptions;
using Medinilla.Core.Ocpp201.DataAccess.Relational;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;
using Microsoft.Extensions.Logging;
using ChargingStation = Medinilla.Core.Ocpp201.DataAccess.Relational.Models.ChargingStation;
using DbToken = Medinilla.Core.Ocpp201.DataAccess.Relational.Models.Authorization.IdToken;
using DbIdTokenType = Medinilla.Core.Ocpp201.DataAccess.Relational.Enums.IdTokenType;

namespace Medinilla.Core.Ocpp201.v1.Services;

public class IdTokenService(
    ILogger<IdTokenService> logger,
    MedinillaOcppDbContext context
    ) : IIdTokenService
{
    private const int TokenLength = 20;
    private const string TokenAlphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    private static IdToken MapToContractToken(DbToken token)
    {
        return new IdToken
        {
            Token = token.Token,
            Type = Enum.Parse<IdTokenType>(token.IdType.ToString()),
        };
    }

    private static string GenerateToken() =>
        new(RandomNumberGenerator.GetItems<char>(TokenAlphabet, TokenLength));
    
    public async Task<IdToken> GenerateCentralToken(
        string clientIdentifier,
        Guid authUserId,
        long durationSeconds,
        string correlationId)
    {
        ChargingStation chargingStation;
        try
        {
            chargingStation = await context.GetChargingStation(clientIdentifier);
        }
        catch (AggregateRootNotFoundException e)
        {
            logger.LogError(
                "{ci}: Failed to generate central token type. Client Identifier not found.",
                clientIdentifier);
            throw;
        }

        var authUser = chargingStation.AuthorizationUsers.FirstOrDefault(u => u.Id == authUserId);
        if (authUser is null)
        {
            logger.LogError(
                "{ci}: Failed to generate central Id Token: User with id \"{uid}\" not found.",
                clientIdentifier,
                authUserId);
            throw new AuthorizationUserNotFoundException();
        }

        var created = DateTime.UtcNow;
        var expiry = created.AddSeconds(durationSeconds);
        var rawToken = GenerateToken();

        var token = new DbToken()
        {
            AuthorizationUserId = authUserId,
            Blocked = false,
            CreatedDate = created,
            ExpiryDate = expiry,
            IdType = DbIdTokenType.Central,
            Token = rawToken,
        };
        chargingStation.IdTokens.Add(token);

        await context.SaveChangesAsync();

        return MapToContractToken(token);
    }

    public async Task ReleaseCentralToken(DbToken token)
    {
        token.Blocked = true;
        await context.SaveChangesAsync();
    }
}