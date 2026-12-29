using DbIdToken = Medinilla.Core.DataAccess.Relational.Models.Authorization.IdToken;

namespace Medinilla.Core.Services;

public interface IIdTokenService
{
    Task<IssuedToken> GenerateCentralToken(string clientIdentifier, Guid authUserId, long durationSeconds, string correlationId);
    Task ReleaseCentralToken(DbIdToken token);
}
