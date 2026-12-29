using System.Security.Cryptography;
using Medinilla.Core.DataAccess.Exceptions;
using Medinilla.Core.DataAccess.Relational;
using Medinilla.Core.Exceptions;
using Microsoft.Extensions.Logging;
using ChargingStation = Medinilla.Core.DataAccess.Relational.Models.ChargingStation;
using DbToken = Medinilla.Core.DataAccess.Relational.Models.Authorization.IdToken;
using DbIdTokenType = Medinilla.Core.DataAccess.Relational.Enums.IdTokenType;

namespace Medinilla.Core.Services;

public class IdTokenService(
    ILogger<IdTokenService> logger,
    MedinillaOcppDbContext context
    ) : IIdTokenService
{
    private const int TokenLength = 20;
    private const string TokenAlphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    private static string GenerateToken() =>
        new(RandomNumberGenerator.GetItems<char>(TokenAlphabet, TokenLength));

    public async Task<IssuedToken> GenerateCentralToken(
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

        return new IssuedToken(token.Token, token.IdType, expiry);
    }

    public async Task ReleaseCentralToken(DbToken token)
    {
        token.Blocked = true;
        await context.SaveChangesAsync();
    }
}
