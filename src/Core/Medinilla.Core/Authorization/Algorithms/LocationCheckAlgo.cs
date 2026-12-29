
namespace Medinilla.Core.Authorization;

public class LocationCheckAlgo : IAuthAlgorithm
{
    public int Priority => 1;

    public AuthorizationAlgorithm Algorithm => AuthorizationAlgorithm.LocationCheck;

    public Task<TokenAuthorizationStatus> Authorize(AuthorizationContext context)
    {
        var status = TokenAuthorizationStatus.Accepted;

        var authDetails = AuthDetailsBlob.Read(context.AuthorizationDetails.AuthBlob);
        if (authDetails is not null &&
            authDetails.LocationCheck is not null &&
            context.LocationName is not null)
        {
            status = authDetails.LocationCheck.BlockedLocations.Contains(context.LocationName) ?
                TokenAuthorizationStatus.NotAtThisLocation :
                TokenAuthorizationStatus.Accepted;
        }

        return Task.FromResult(status);
    }
}
