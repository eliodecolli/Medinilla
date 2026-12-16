using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;
using DbIdToken = Medinilla.Core.Ocpp201.DataAccess.Relational.Models.Authorization.IdToken;

namespace Medinilla.Core.Ocpp201.Interfaces.Services;

public interface IIdTokenService
{
    Task<IdToken> GenerateCentralToken(string clientIdentifier, Guid authUserId, long durationSeconds, string correlationId);
    Task ReleaseCentralToken(DbIdToken token);
}