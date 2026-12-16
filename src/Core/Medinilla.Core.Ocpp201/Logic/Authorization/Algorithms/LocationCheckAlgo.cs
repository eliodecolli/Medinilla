using Medinilla.Core.Ocpp201.Interfaces;
using Medinilla.Core.Ocpp201.DataTypes.Contracts.Common;
using Medinilla.Core.Ocpp201.Logic.Authorization;
using System.Text.Json;

namespace Medinilla.Core.Ocpp201.Logic.Authorization.Algorithms;

public class LocationCheckAlgo : IAuthAlgorithm
{
    public int Priority => 1;

    public AuthorizationAlgorithm Algorithm => AuthorizationAlgorithm.LocationCheck;

    public Task<string> Authorize(AuthorizationContext context)
    {
        var status = AuthorizeStatus.Accepted;

        var authDetails = context.AuthorizationDetails.AuthBlob.Deserialize<AuthDetailsBlob>();
        if (authDetails is not null &&
            authDetails.LocationCheck is not null &&
            context.LocationName is not null)
        {
            status = authDetails.LocationCheck.BlockedLocations.Contains(context.LocationName) ?
                AuthorizeStatus.Accepted :
                AuthorizeStatus.NotAtThisLocation;
        }

        return Task.FromResult(status);
    }
}