using Medinilla.Core.Ocpp201.Interfaces;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;
using Medinilla.Core.Ocpp201.Logic.Authorization;

namespace Medinilla.Core.Ocpp201.Logic.Authorization.Algorithms;

public sealed class ExpiryCheckAlgo : IAuthAlgorithm
{
    public AuthorizationAlgorithm Algorithm => AuthorizationAlgorithm.ExpirationCheck;

    public int Priority => 1;

    public Task<string> Authorize(AuthorizationContext context)
    {
        var status = AuthorizeStatus.Accepted;

        if (context.IdToken is not null)
        {
            status = DateTime.UtcNow > context.IdToken.ExpiryDate ?
            AuthorizeStatus.Expired :
            AuthorizeStatus.Accepted;
        }

        return Task.FromResult(status);
    }
}