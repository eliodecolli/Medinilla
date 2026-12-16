using Medinilla.Core.Ocpp201.DataAccess.Relational.Models;
using Medinilla.Core.Ocpp201.DataAccess.Relational.Models.Authorization;

namespace Medinilla.Core.Ocpp201.Logic.Authorization;

public static class AuthUtils
{
    public static AuthorizationContext GenerateAuthContext(
        ChargingStation cs,
        int? evseId,
        IdToken? idToken = null,
        bool skipIfNullToken = false)
    {
        return new AuthorizationContext()
        {
            LocationName = cs.Location,
            EvseId = evseId,
            AuthorizationDetails = cs.AuthorizationDetails,
            IdToken = idToken,
            SkipIfNullToken = skipIfNullToken,
        };
    }
}